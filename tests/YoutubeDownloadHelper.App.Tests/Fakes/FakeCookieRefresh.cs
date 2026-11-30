using System.Collections.Concurrent;
using System.Net;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts.Auth;
using YoutubeDownloadHelper.Contracts.Messages;

namespace YoutubeDownloadHelper.App.Tests.Fakes;

/// <summary>The engine's refresh endpoints without an engine: hands out <see cref="Jar"/> under a 2-minute lease.</summary>
public sealed class FakeAuthRefreshClient(TimeProvider time) : IAuthRefreshClient
{
    private readonly ConcurrentQueue<AuthRefreshCompleteRequest> _completed = new();
    private int _begins;
    private int _leases;

    public static IReadOnlyList<CookieInfo> Jar { get; } =
    [
        new(".youtube.com", "/", "__Secure-1PSIDTS", "gen1", Secure: true, HttpOnly: true, Expires: new DateTimeOffset(2027, 12, 1, 0, 0, 0, TimeSpan.Zero)),
        new(".youtube.com", "/", "LOGIN_INFO", "login-value", Secure: true, HttpOnly: true, Expires: new DateTimeOffset(2027, 12, 1, 0, 0, 0, TimeSpan.Zero)),
    ];

    public event EventHandler? RefreshRequested;

    public AuthStatus? Status { get; set; } = AuthStatus.Valid;

    /// <summary>When set, <c>begin</c> fails with this code (409).</summary>
    public string? BeginError { get; set; }

    /// <summary>When set, <c>complete</c> fails with this code (409/422).</summary>
    public string? CompleteError { get; set; }

    public int Begins => Volatile.Read(ref _begins);

    public IReadOnlyList<AuthRefreshCompleteRequest> Completed => [.. _completed];

    public void RequestRefresh() => RefreshRequested?.Invoke(this, EventArgs.Empty);

    public Task<AuthRefreshBeginResponse> BeginAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _begins);
        if (BeginError is { } code)
        {
            throw new EngineApiException(HttpStatusCode.Conflict, new EngineMessage(code, code));
        }

        var lease = Interlocked.Increment(ref _leases).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Task.FromResult(new AuthRefreshBeginResponse("lease-" + lease, time.GetUtcNow() + TimeSpan.FromMinutes(2), Jar));
    }

    public Task<AuthRefreshCompleteResponse> CompleteAsync(AuthRefreshCompleteRequest request, CancellationToken cancellationToken)
    {
        _completed.Enqueue(request);
        if (CompleteError is { } code)
        {
            throw new EngineApiException(HttpStatusCode.UnprocessableEntity, new EngineMessage(code, code));
        }

        return Task.FromResult(new AuthRefreshCompleteResponse(new AuthInfo(AuthStatus.Valid), request.Cookies.Count));
    }
}

/// <summary>The hidden browser without WebView2 or Google: "rotates" the jar, or waits for <see cref="Pending"/>.</summary>
public sealed class FakeBrowserCookieRefresher : IBrowserCookieRefresher
{
    private readonly ConcurrentQueue<IReadOnlyList<CookieInfo>> _visits = new();

    public static IReadOnlyList<CookieInfo> Rotated { get; } =
    [
        new(".youtube.com", "/", "__Secure-1PSIDTS", "gen2", Secure: true, HttpOnly: true, Expires: new DateTimeOffset(2027, 12, 1, 0, 0, 0, TimeSpan.Zero)),
        new(".youtube.com", "/", "LOGIN_INFO", "login-value", Secure: true, HttpOnly: true, Expires: new DateTimeOffset(2027, 12, 1, 0, 0, 0, TimeSpan.Zero)),
        new(".google.com", "/", "NID", "nid-value", Secure: true),
    ];

    public bool IsAvailable { get; set; } = true;

    public BrowserRefreshResult Result { get; set; } = new(BrowserRefreshOutcome.Refreshed, Rotated, PageLoggedIn: true);

    /// <summary>When set, a visit waits for it (or for its token).</summary>
    public TaskCompletionSource<BrowserRefreshResult>? Pending { get; set; }

    /// <summary>Runs during a visit (e.g. to check that the profile is held).</summary>
    public Action? During { get; set; }

    public string? ProfileFolder { get; private set; }

    public IReadOnlyList<IReadOnlyList<CookieInfo>> Visits => [.. _visits];

    public async Task<BrowserRefreshResult> RefreshAsync(string profileFolder, IReadOnlyList<CookieInfo> cookies, CancellationToken cancellationToken)
    {
        ProfileFolder = profileFolder;
        _visits.Enqueue(cookies);
        During?.Invoke();
        return Pending is { } pending ? await pending.Task.WaitAsync(cancellationToken) : Result;
    }
}
