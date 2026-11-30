using System.IO;
using Microsoft.Extensions.Time.Testing;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.Contracts.Auth;

namespace YoutubeDownloadHelper.App.Tests.Services;

public sealed class CookieRefreshServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ydh-cookie-refresh-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeAuthRefreshClient _client;
    private readonly FakeBrowserCookieRefresher _browser = new();
    private readonly WebViewProfile _profile;
    private readonly AppPreferencesStore _preferences;

    public CookieRefreshServiceTests()
    {
        _client = new FakeAuthRefreshClient(_time);
        _profile = new WebViewProfile(Path.Combine(_folder, "webview-profile"), _time);
        _preferences = new AppPreferencesStore(Path.Combine(_folder, "app.json"));
    }

    public void Dispose()
    {
        _profile.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task Refresh_hands_the_lease_jar_to_the_browser_and_its_youtube_cookies_back()
    {
        using var service = NewService();

        var outcome = await service.RefreshAsync();

        Assert.Equal(CookieRefreshOutcome.Refreshed, outcome);
        Assert.Equal(1, _client.Begins);
        Assert.Equal(FakeAuthRefreshClient.Jar, Assert.Single(_browser.Visits));
        Assert.Equal(_profile.Folder, _browser.ProfileFolder);
        var completed = Assert.Single(_client.Completed);
        Assert.Equal("lease-1", completed.LeaseId);
        Assert.Equal(["LOGIN_INFO", "__Secure-1PSIDTS"], completed.Cookies.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.Equal("gen2", completed.Cookies.Single(c => c.Name == "__Secure-1PSIDTS").Value);
        Assert.Equal(Now, _preferences.Load().LastCookieRefresh);
        Assert.Equal(Now + CookieRefreshService.Interval, service.NextRun);
    }

    [Fact]
    public async Task First_start_counts_the_interval_from_now_and_runs_once_it_passes()
    {
        using var service = NewService();

        service.Start();

        Assert.Equal(Now, _preferences.Load().LastCookieRefresh);
        Assert.Equal(Now + CookieRefreshService.Interval, service.NextRun);
        _time.Advance(CookieRefreshService.Interval - TimeSpan.FromMinutes(1));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(0, _client.Begins);

        _time.Advance(TimeSpan.FromMinutes(1));
        await Eventually.True(() => _client.Completed.Count == 1);
        await Eventually.True(() => service.NextRun == _time.GetUtcNow() + CookieRefreshService.Interval);
        Assert.Equal(_time.GetUtcNow(), _preferences.Load().LastCookieRefresh);
    }

    [Fact]
    public async Task An_overdue_refresh_runs_shortly_after_start()
    {
        _preferences.Save(new AppPreferences(LastCookieRefresh: Now - TimeSpan.FromHours(30)));
        using var service = NewService();

        service.Start();

        Assert.Equal(Now + CookieRefreshService.StartDelay, service.NextRun);
        _time.Advance(CookieRefreshService.StartDelay);
        await Eventually.True(() => _client.Completed.Count == 1);
    }

    [Fact]
    public void The_schedule_spans_app_restarts()
    {
        _preferences.Save(new AppPreferences(LastCookieRefresh: Now - TimeSpan.FromHours(20)));
        using var service = NewService();

        service.Start();

        Assert.Equal(Now + TimeSpan.FromHours(4), service.NextRun);
    }

    [Fact]
    public async Task An_engine_request_runs_at_once_and_restarts_the_interval()
    {
        using var service = NewService();
        service.Start();
        _time.Advance(TimeSpan.FromHours(10));

        _client.RequestRefresh();

        await Eventually.True(() => _client.Completed.Count == 1);
        await Eventually.True(() => service.NextRun == _time.GetUtcNow() + CookieRefreshService.Interval);
    }

    [Fact]
    public async Task An_engine_request_runs_even_when_the_store_says_expired()
    {
        _client.Status = AuthStatus.Expired;
        using var service = NewService();

        Assert.Equal(CookieRefreshOutcome.Refreshed, await service.RefreshAsync(requested: true));
    }

    [Fact]
    public async Task It_holds_the_profile_while_the_browser_runs_and_releases_it_after()
    {
        bool? heldDuring = null;
        _browser.During = () =>
        {
            using var other = _profile.TryUse();
            heldDuring = other is null;
        };
        using var service = NewService();

        await service.RefreshAsync();

        Assert.True(heldDuring);
        using var after = _profile.TryUse();
        Assert.NotNull(after);
    }

    [Fact]
    public async Task It_never_runs_while_the_login_window_uses_the_profile_and_tries_again_later()
    {
        using var service = NewService();
        service.Start();
        var login = await _profile.UseAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CookieRefreshOutcome.ProfileInUse, await service.RefreshAsync());

        Assert.Equal(0, _client.Begins);
        Assert.Empty(_browser.Visits);
        Assert.Equal(Now + CookieRefreshService.RetryDelay, service.NextRun);
        Assert.Equal(Now, _preferences.Load().LastCookieRefresh);

        login.Dispose();
        _time.Advance(CookieRefreshService.RetryDelay);
        await Eventually.True(() => _client.Completed.Count == 1);
    }

    [Fact]
    public async Task A_requested_refresh_skipped_for_the_login_window_keeps_the_schedule()
    {
        using var service = NewService();
        service.Start();
        using var login = await _profile.UseAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CookieRefreshOutcome.ProfileInUse, await service.RefreshAsync(requested: true));

        Assert.Equal(Now + CookieRefreshService.Interval, service.NextRun);
    }

    [Theory]
    [InlineData(null, CookieRefreshOutcome.NotConnected)]
    [InlineData(AuthStatus.NotLoggedIn, CookieRefreshOutcome.NotLoggedIn)]
    [InlineData(AuthStatus.Expired, CookieRefreshOutcome.NotLoggedIn)]
    public async Task A_scheduled_refresh_is_skipped_without_an_engine_or_a_login(AuthStatus? status, CookieRefreshOutcome expected)
    {
        _client.Status = status;
        using var service = NewService();

        Assert.Equal(expected, await service.RefreshAsync());

        Assert.Equal(0, _client.Begins);
        Assert.Equal(Now + CookieRefreshService.RetryDelay, service.NextRun);
    }

    [Fact]
    public async Task It_is_skipped_without_the_WebView2_runtime()
    {
        _browser.IsAvailable = false;
        using var service = NewService();

        Assert.Equal(CookieRefreshOutcome.BrowserMissing, await service.RefreshAsync());

        Assert.Equal(0, _client.Begins);
    }

    [Theory]
    [InlineData(AuthCodes.RefreshInProgress, CookieRefreshOutcome.BeginFailed)]
    [InlineData(AuthCodes.NotLoggedIn, CookieRefreshOutcome.NotLoggedIn)]
    public async Task A_refused_begin_runs_no_browser_and_tries_again_later(string code, CookieRefreshOutcome expected)
    {
        _client.BeginError = code;
        using var service = NewService();

        Assert.Equal(expected, await service.RefreshAsync());

        Assert.Empty(_browser.Visits);
        Assert.Equal(Now + CookieRefreshService.RetryDelay, service.NextRun);
        Assert.Null(_preferences.Load().LastCookieRefresh);
    }

    [Fact]
    public async Task A_failed_browser_visit_completes_nothing_and_waits_a_full_interval()
    {
        _browser.Result = new BrowserRefreshResult(BrowserRefreshOutcome.Failed, [], Error: "crashed");
        using var service = NewService();

        Assert.Equal(CookieRefreshOutcome.BrowserFailed, await service.RefreshAsync());

        Assert.Empty(_client.Completed);
        Assert.Equal(Now + CookieRefreshService.Interval, service.NextRun);
        Assert.Equal(Now, _preferences.Load().LastCookieRefresh);
    }

    [Fact]
    public async Task The_browser_is_stopped_before_the_lease_runs_out()
    {
        _browser.Pending = new TaskCompletionSource<BrowserRefreshResult>();
        using var service = NewService();

        var run = service.RefreshAsync();
        await Eventually.True(() => _browser.Visits.Count == 1);
        _time.Advance(TimeSpan.FromMinutes(2) - CookieRefreshService.LeaseMargin - TimeSpan.FromSeconds(1));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(run.IsCompleted);

        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(CookieRefreshOutcome.BrowserFailed, await run.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        Assert.Empty(_client.Completed);
    }

    [Theory]
    [InlineData(AuthCodes.RefreshRejected)]
    [InlineData(AuthCodes.RefreshNoLease)]
    [InlineData(AuthCodes.RefreshSuperseded)]
    public async Task A_rejected_result_is_logged_quietly(string code)
    {
        _client.CompleteError = code;
        using var service = NewService();

        Assert.Equal(CookieRefreshOutcome.Rejected, await service.RefreshAsync());

        Assert.Equal(Now + CookieRefreshService.Interval, service.NextRun);
    }

    [Fact]
    public async Task Requests_during_a_run_join_it()
    {
        _browser.Pending = new TaskCompletionSource<BrowserRefreshResult>();
        using var service = NewService();

        var first = service.RefreshAsync();
        await Eventually.True(() => _browser.Visits.Count == 1);
        _client.RequestRefresh();
        var second = service.RefreshAsync(requested: true);
        _browser.Pending.SetResult(_browser.Result);

        Assert.Same(first, second);
        Assert.Equal(CookieRefreshOutcome.Refreshed, await first);
        Assert.Equal(1, _client.Begins);
    }

    [Fact]
    public async Task Dispose_stops_the_schedule()
    {
        var service = NewService();
        service.Start();

        service.Dispose();
        _time.Advance(CookieRefreshService.Interval * 2);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.Equal(0, _client.Begins);
    }

    private CookieRefreshService NewService() => new(_client, _browser, _profile, _preferences, _time);
}
