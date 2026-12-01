using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Web.WebView2.Core;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Contracts.Auth;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>
/// The browser refresh's hidden WebView2 (PLAN.md §5.7 point 4, <c>docs/spikes/cookie-refresh.md</c>): a WebView2
/// controller in a window that is never shown, on the UI thread. It starts from an empty profile, injects the jar
/// (Secure cookies as <c>SameSite=None</c>, others <c>Lax</c>), loads YouTube, waits <see cref="IdleWait"/> for the page's
/// <c>RotateCookies</c>, reads the <c>youtube.com</c> cookies and deletes every cookie from the profile again, so the
/// profile never keeps a live copy of the session.
/// </summary>
public sealed class HiddenCookieRefresher(Dispatcher dispatcher, ILogger<HiddenCookieRefresher>? logger = null) : IBrowserCookieRefresher
{
    /// <summary>How long the page gets after it loaded: <c>RotateCookies</c> returns ~2–5 s after the load.</summary>
    public static readonly TimeSpan IdleWait = TimeSpan.FromSeconds(20);

    /// <summary>How long the first load of YouTube may take.</summary>
    public static readonly TimeSpan NavigationTimeout = TimeSpan.FromSeconds(45);

    private static readonly Uri YouTube = new("https://www.youtube.com/");

    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    public bool IsAvailable
    {
        get
        {
            try
            {
                return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
            }
            catch (WebView2RuntimeNotFoundException)
            {
                return false;
            }
        }
    }

    public Task<BrowserRefreshResult> RefreshAsync(string profileFolder, IReadOnlyList<CookieInfo> cookies, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profileFolder);
        ArgumentNullException.ThrowIfNull(cookies);
        return dispatcher.InvokeAsync(() => RunAsync(profileFolder, cookies, cancellationToken)).Task.Unwrap();
    }

    private async Task<BrowserRefreshResult> RunAsync(string profileFolder, IReadOnlyList<CookieInfo> cookies, CancellationToken cancellationToken)
    {
        HwndSource? host = null;
        CoreWebView2Controller? controller = null;
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: profileFolder);

            // A top-level window without WS_VISIBLE: never shown, but a real parent for the controller.
            host = new HwndSource(new HwndSourceParameters("YoutubeDownloadHelper.CookieRefresh") { WindowStyle = 0, Width = 1, Height = 1 });
            controller = await environment.CreateCoreWebView2ControllerAsync(host.Handle);
            controller.Bounds = new System.Drawing.Rectangle(0, 0, 1280, 720);
            controller.IsVisible = true;
            var core = controller.CoreWebView2;
            core.IsMuted = true;
            core.Settings.AreDefaultScriptDialogsEnabled = false;

            var manager = core.CookieManager;
            manager.DeleteAllCookies();
            var injected = Inject(manager, cookies);
            _logger.LogInformation("Cookie refresh: injected {Injected} of {Count} cookies.", injected, cookies.Count);

            var loaded = new TaskCompletionSource<CoreWebView2WebErrorStatus?>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess ? null : e.WebErrorStatus);
            core.Navigate(YouTube.AbsoluteUri);
            if (await loaded.Task.WaitAsync(NavigationTimeout, cancellationToken) is { } error)
            {
                return Failed($"YouTube did not load: {error}");
            }

            await Task.Delay(IdleWait, cancellationToken);
            var loggedIn = await ReadLoggedInAsync(core);

            // Every cookie of the profile (an empty URI), then only youtube.com's (accounts.youtube.com's are host-only).
            var exported = LoginCookies.YouTubeOnly(await ReadAsync(manager));
            manager.DeleteAllCookies();
            return new BrowserRefreshResult(BrowserRefreshOutcome.Refreshed, exported, loggedIn);
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            return new BrowserRefreshResult(BrowserRefreshOutcome.RuntimeMissing, [], Error: ex.Message);
        }
        catch (TimeoutException)
        {
            return Failed("YouTube did not load in time.");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            return Failed(ex.Message);
        }
        finally
        {
            if (controller is not null)
            {
                try
                {
                    // Also on failure: the profile must not keep a copy of the session that a later visit could rotate.
                    controller.CoreWebView2.CookieManager.DeleteAllCookies();
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException)
                {
                    _logger.LogWarning("Cookie refresh: could not delete the profile's cookies: {Error}", ex.Message);
                }

                controller.Close();
            }

            host?.Dispose();
        }
    }

    private int Inject(CoreWebView2CookieManager manager, IReadOnlyList<CookieInfo> cookies)
    {
        var now = DateTimeOffset.UtcNow;
        var injected = 0;
        foreach (var c in cookies)
        {
            if (c.Expires is { } expires && expires <= now)
            {
                continue;
            }

            try
            {
                // A leading dot on the domain makes a domain cookie, as in the export.
                var cookie = manager.CreateCookie(c.Name, c.Value, c.Domain, c.Path);
                cookie.IsSecure = c.Secure;
                cookie.IsHttpOnly = c.HttpOnly;
                cookie.SameSite = c.Secure ? CoreWebView2CookieSameSiteKind.None : CoreWebView2CookieSameSiteKind.Lax;
                if (c.Expires is { } at)
                {
                    cookie.Expires = at.UtcDateTime;
                }

                manager.AddOrUpdateCookie(cookie);
                injected++;
            }
            catch (Exception ex) when (ex is ArgumentException or COMException)
            {
                _logger.LogWarning("Cookie refresh: cookie {Name} on {Domain} not injected: {Error}", c.Name, c.Domain, ex.Message);
            }
        }

        return injected;
    }

    private static async Task<bool?> ReadLoggedInAsync(CoreWebView2 core)
    {
        try
        {
            var json = await core.ExecuteScriptAsync("window.ytcfg && ytcfg.get ? ytcfg.get('LOGGED_IN') : null");
            return json switch
            {
                "true" => true,
                "false" => false,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<CookieInfo>> ReadAsync(CoreWebView2CookieManager manager)
    {
        var cookies = await manager.GetCookiesAsync(string.Empty);
        return [.. cookies.Select(c => new CookieInfo(
            c.Domain, c.Path, c.Name, c.Value, c.IsSecure, c.IsHttpOnly,
            c.IsSession ? null : new DateTimeOffset(c.Expires.ToUniversalTime())))];
    }

    private static BrowserRefreshResult Failed(string error) => new(BrowserRefreshOutcome.Failed, [], Error: error);
}
