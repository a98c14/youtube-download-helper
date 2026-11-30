using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts.Auth;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>The engine's side of a browser cookie refresh (PLAN.md §5.7 point 4). Behind an interface for tests.</summary>
public interface IAuthRefreshClient
{
    /// <summary>The engine asked for a browser refresh (<c>auth.refreshRequested</c>, recovery ladder step (c)).</summary>
    event EventHandler? RefreshRequested;

    /// <summary>The login status as the store knows it; null while no engine is connected.</summary>
    AuthStatus? Status { get; }

    /// <summary><c>POST /auth/refresh/begin</c>.</summary>
    Task<AuthRefreshBeginResponse> BeginAsync(CancellationToken cancellationToken);

    /// <summary><c>PUT /auth/refresh/complete</c>; a rejection throws an <see cref="EngineApiException"/>.</summary>
    Task<AuthRefreshCompleteResponse> CompleteAsync(AuthRefreshCompleteRequest request, CancellationToken cancellationToken);
}

/// <summary><see cref="IAuthRefreshClient"/> over the app's engine connection.</summary>
public sealed class EngineAuthRefreshClient : IAuthRefreshClient
{
    private readonly EngineSession _session;

    public EngineAuthRefreshClient(EngineSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        session.Store.AuthRefreshRequested += (_, _) => RefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? RefreshRequested;

    public AuthStatus? Status => _session.Store.Client is null ? null : _session.Store.Auth?.Status;

    private EngineClient Client => _session.Store.Client ?? throw new InvalidOperationException("No engine is connected.");

    public Task<AuthRefreshBeginResponse> BeginAsync(CancellationToken cancellationToken) =>
        Client.BeginAuthRefreshAsync(cancellationToken);

    public Task<AuthRefreshCompleteResponse> CompleteAsync(AuthRefreshCompleteRequest request, CancellationToken cancellationToken) =>
        Client.CompleteAuthRefreshAsync(request, cancellationToken);
}

/// <summary>How the hidden browser visit ended.</summary>
public enum BrowserRefreshOutcome
{
    /// <summary>The page loaded and the cookies were read (<see cref="BrowserRefreshResult.Cookies"/>).</summary>
    Refreshed,

    /// <summary>The WebView2 runtime is not installed.</summary>
    RuntimeMissing,

    /// <summary>WebView2 failed, the page did not load, or it ran out of time.</summary>
    Failed,
}

/// <param name="Outcome">How it ended.</param>
/// <param name="Cookies">The profile's cookies after the visit, when refreshed.</param>
/// <param name="PageLoggedIn">What YouTube's page said (<c>ytcfg LOGGED_IN</c>), for the log; null when unknown.</param>
/// <param name="Error">What failed, for the log.</param>
public sealed record BrowserRefreshResult(
    BrowserRefreshOutcome Outcome,
    IReadOnlyList<CookieInfo> Cookies,
    bool? PageLoggedIn = null,
    string? Error = null);

/// <summary>
/// The hidden WebView2 of a browser refresh (PLAN.md §5.7 point 4, <c>docs/spikes/cookie-refresh.md</c>): deletes the
/// profile's cookies, injects the jar, loads YouTube, waits until the page is idle, reads the cookies and deletes them
/// from the profile again. Behind an interface so the refresh is tested without WebView2 or a Google account.
/// </summary>
public interface IBrowserCookieRefresher
{
    /// <summary>Whether the WebView2 runtime is installed.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Runs the visit on the profile folder (the caller holds <see cref="WebViewProfile"/>). Returns
    /// <see cref="BrowserRefreshOutcome.Failed"/> instead of throwing; the profile holds no cookies afterwards.
    /// </summary>
    Task<BrowserRefreshResult> RefreshAsync(string profileFolder, IReadOnlyList<CookieInfo> cookies, CancellationToken cancellationToken);
}

/// <summary>No browser refresh (tests of other parts).</summary>
public sealed class NoBrowserCookieRefresher : IBrowserCookieRefresher
{
    public bool IsAvailable => false;

    public Task<BrowserRefreshResult> RefreshAsync(string profileFolder, IReadOnlyList<CookieInfo> cookies, CancellationToken cancellationToken) =>
        Task.FromResult(new BrowserRefreshResult(BrowserRefreshOutcome.RuntimeMissing, []));
}

/// <summary>How a run of <see cref="CookieRefreshService"/> ended.</summary>
public enum CookieRefreshOutcome
{
    /// <summary>The engine verified and kept the refreshed cookies.</summary>
    Refreshed,

    /// <summary>Skipped: no engine is connected.</summary>
    NotConnected,

    /// <summary>Skipped: no cookies are stored, or the login expired (a scheduled run only).</summary>
    NotLoggedIn,

    /// <summary>Skipped: another WebView2 (the login window) uses the profile.</summary>
    ProfileInUse,

    /// <summary>Skipped: the WebView2 runtime is not installed.</summary>
    BrowserMissing,

    /// <summary>Skipped: <c>begin</c> failed (another refresh holds the lease, or the engine did not answer).</summary>
    BeginFailed,

    /// <summary>The lease was taken, but the browser visit failed; the lease expires on its own.</summary>
    BrowserFailed,

    /// <summary>The engine refused the result (verification failed, lease expired or superseded); the stored jar stays.</summary>
    Rejected,

    /// <summary>The result could not be handed back (the engine did not answer).</summary>
    CompleteFailed,
}

/// <summary>
/// The background browser cookie refresh (PLAN.md §5.7 point 4, §7.4): every <see cref="Interval"/> while the app runs
/// (the last run is kept in <c>app.json</c>, so the interval spans app restarts) and when the engine asks for one
/// (<see cref="IAuthRefreshClient.RefreshRequested"/>). It never runs while the login window uses the profile, takes the
/// lease, runs the hidden browser within it and hands the result back. Failures are logged, never shown: a lost or
/// rejected result leaves the stored jar valid as the "previous" value.
/// </summary>
public sealed class CookieRefreshService : IDisposable
{
    /// <summary>How often a refresh runs.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>When a scheduled run was skipped before it took the lease, how long until it tries again.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(15);

    /// <summary>An overdue refresh waits this long after <see cref="Start"/>, so the engine is connected first.</summary>
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(1);

    /// <summary>The browser visit must end this long before the lease does, so <c>complete</c> still finds it.</summary>
    public static readonly TimeSpan LeaseMargin = TimeSpan.FromSeconds(10);

    private readonly IAuthRefreshClient _client;
    private readonly IBrowserCookieRefresher _browser;
    private readonly WebViewProfile _profile;
    private readonly AppPreferencesStore _preferences;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _lock = new();
    private Task<CookieRefreshOutcome>? _running;
    private ITimer? _timer;
    private bool _disposed;

    public CookieRefreshService(
        IAuthRefreshClient client,
        IBrowserCookieRefresher browser,
        WebViewProfile profile,
        AppPreferencesStore preferences,
        TimeProvider? timeProvider = null,
        ILogger<CookieRefreshService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(preferences);
        _client = client;
        _browser = browser;
        _profile = profile;
        _preferences = preferences;
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        client.RefreshRequested += (_, _) => _ = RefreshAsync(requested: true);
    }

    /// <summary>When the next scheduled run is due; null before <see cref="Start"/>.</summary>
    public DateTimeOffset? NextRun { get; private set; }

    /// <summary>Schedules the runs: <see cref="Interval"/> after the last one (the first counts from now).</summary>
    public void Start()
    {
        var now = _time.GetUtcNow();
        var last = _preferences.Load().LastCookieRefresh;
        if (last is null)
        {
            // A fresh install or the first version with the refresh: count from now rather than refresh at once.
            _preferences.Update(p => p with { LastCookieRefresh = now });
            last = now;
        }

        var due = last.Value + Interval - now;
        Schedule(due < StartDelay ? StartDelay : due > Interval ? Interval : due);
    }

    /// <summary>
    /// Runs a refresh now (a scheduled one when <paramref name="requested"/> is false). While one runs, returns that one.
    /// Never throws.
    /// </summary>
    public Task<CookieRefreshOutcome> RefreshAsync(bool requested = false)
    {
        lock (_lock)
        {
            if (_running is { IsCompleted: false } running)
            {
                return running;
            }

            return _running = RunAsync(requested);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }

        // Not disposed: a run that is still going reads its token.
        _stopping.Cancel();
    }

    private async Task<CookieRefreshOutcome> RunAsync(bool requested)
    {
        // Out of RefreshAsync's lock before anything else happens.
        await Task.Yield();
        var outcome = await RefreshCoreAsync(requested);
        if (outcome is CookieRefreshOutcome.Refreshed or CookieRefreshOutcome.BrowserFailed
            or CookieRefreshOutcome.Rejected or CookieRefreshOutcome.CompleteFailed)
        {
            // The lease was taken, so the browser may have rotated the jar: wait a full interval (never refresh in a loop).
            var now = _time.GetUtcNow();
            _preferences.Update(p => p with { LastCookieRefresh = now });
            Schedule(Interval);
        }
        else if (!requested)
        {
            Schedule(RetryDelay);
        }

        return outcome;
    }

    private async Task<CookieRefreshOutcome> RefreshCoreAsync(bool requested)
    {
        var kind = requested ? "requested" : "scheduled";
        if (_client.Status is not { } status)
        {
            _logger.LogInformation("Browser cookie refresh ({Kind}) skipped: no engine is connected.", kind);
            return CookieRefreshOutcome.NotConnected;
        }

        if (!requested && status is AuthStatus.NotLoggedIn or AuthStatus.Expired)
        {
            return CookieRefreshOutcome.NotLoggedIn;
        }

        if (!_browser.IsAvailable)
        {
            _logger.LogWarning("Browser cookie refresh ({Kind}) skipped: the WebView2 runtime is not installed.", kind);
            return CookieRefreshOutcome.BrowserMissing;
        }

        using var profile = _profile.TryUse();
        if (profile is null)
        {
            // The login window is open; the login it leads to brings fresh cookies anyway.
            _logger.LogInformation("Browser cookie refresh ({Kind}) skipped: the login window uses the WebView2 profile.", kind);
            return CookieRefreshOutcome.ProfileInUse;
        }

        AuthRefreshBeginResponse lease;
        try
        {
            lease = await _client.BeginAsync(_stopping.Token);
        }
        catch (EngineApiException ex) when (string.Equals(ex.Code, AuthCodes.NotLoggedIn, StringComparison.Ordinal))
        {
            _logger.LogInformation("Browser cookie refresh ({Kind}) skipped: the engine has no cookies.", kind);
            return CookieRefreshOutcome.NotLoggedIn;
        }
        catch (Exception ex) when (IsEngineFailure(ex))
        {
            _logger.LogWarning("Browser cookie refresh ({Kind}) could not begin: {Error}", kind, Describe(ex));
            return CookieRefreshOutcome.BeginFailed;
        }

        var budget = lease.ExpiresAt - _time.GetUtcNow() - LeaseMargin;
        BrowserRefreshResult result;
        try
        {
            using var leaseEnd = new CancellationTokenSource(budget > TimeSpan.Zero ? budget : TimeSpan.Zero, _time);
            using var token = CancellationTokenSource.CreateLinkedTokenSource(leaseEnd.Token, _stopping.Token);
            result = await _browser.RefreshAsync(_profile.Folder, lease.Cookies, token.Token);
        }
        catch (OperationCanceledException)
        {
            result = new BrowserRefreshResult(BrowserRefreshOutcome.Failed, [], Error: "the lease ran out");
        }

        if (result.Outcome != BrowserRefreshOutcome.Refreshed)
        {
            // No complete: the lease ends on its own, and the stored jar is still valid as the "previous" value.
            _logger.LogWarning("Browser cookie refresh ({Kind}) failed in the browser ({Outcome}): {Error}", kind, result.Outcome, result.Error);
            return CookieRefreshOutcome.BrowserFailed;
        }

        if (result.PageLoggedIn == false)
        {
            _logger.LogWarning("Browser cookie refresh ({Kind}): YouTube's page did not report a login; the engine verifies the cookies.", kind);
        }

        try
        {
            var completed = await _client.CompleteAsync(
                new AuthRefreshCompleteRequest(lease.LeaseId, LoginCookies.YouTubeOnly(result.Cookies)),
                _stopping.Token);
            _logger.LogInformation("Browser cookie refresh ({Kind}) done: {Stored} cookies stored, login {Status}.", kind, completed.Stored, completed.Auth.Status);
            return CookieRefreshOutcome.Refreshed;
        }
        catch (EngineApiException ex)
        {
            _logger.LogWarning("Browser cookie refresh ({Kind}) rejected by the engine: {Code}", kind, ex.Code);
            return CookieRefreshOutcome.Rejected;
        }
        catch (Exception ex) when (IsEngineFailure(ex))
        {
            _logger.LogWarning("Browser cookie refresh ({Kind}) could not complete: {Error}", kind, Describe(ex));
            return CookieRefreshOutcome.CompleteFailed;
        }
    }

    private void Schedule(TimeSpan delay)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _timer?.Dispose();
            NextRun = _time.GetUtcNow() + delay;
            _timer = _time.CreateTimer(_ => _ = RefreshAsync(), null, delay, Timeout.InfiniteTimeSpan);
        }
    }

    private static bool IsEngineFailure(Exception ex) =>
        ex is EngineApiException or HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException or InvalidOperationException;

    private static string Describe(Exception ex) => ex is EngineApiException api ? api.Code : ex.Message;
}
