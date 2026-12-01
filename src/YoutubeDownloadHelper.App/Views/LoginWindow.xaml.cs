using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Contracts.Auth;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>
/// Google sign-in in WebView2 with the app's own profile (PLAN.md §5.7, <c>docs/spikes/webview2-login.md</c>). It starts
/// without cookies, checks for <see cref="LoginCookies.IsSignedIn"/> after every navigation and on a timer, lets the
/// redirect chain settle, reads the <c>youtube.com</c> cookies, deletes every cookie from the profile and closes.
/// </summary>
public sealed partial class LoginWindow : Window
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(3);

    private readonly WebViewProfile _profile;
    private readonly LocalizationService _localization;
    private readonly TaskCompletionSource<BrowserLoginResult> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DispatcherTimer _poll;
    private WebView2? _browser;
    private IDisposable? _profileUse;
    private bool _checking;
    private bool _finishing;
    private bool _closed;

    public LoginWindow(WebViewProfile profile, LocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(localization);
        _profile = profile;
        _localization = localization;
        InitializeComponent();
        _poll = new DispatcherTimer { Interval = PollInterval };
        _poll.Tick += async (_, _) => await CheckAsync();
        Loaded += async (_, _) => await StartAsync();
        Closed += OnClosed;
    }

    /// <summary>How the sign-in ended; set when the window closes at the latest.</summary>
    public Task<BrowserLoginResult> Result => _result.Task;

    private async Task StartAsync()
    {
        try
        {
            // The background refresh (#57) may hold the profile for up to a couple of minutes.
            var use = _profile.UseAsync();
            if (!use.IsCompleted)
            {
                StatusText.Text = _localization[nameof(Strings.Login_WaitingForProfile)];
            }

            _profileUse = await use;
            if (_closed)
            {
                _profileUse.Dispose();
                return;
            }

            var environment = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: _profile.Folder);
            _browser = new WebView2();
            BrowserHost.Child = _browser;
            await _browser.EnsureCoreWebView2Async(environment);
            if (_closed)
            {
                return;
            }

            var core = _browser.CoreWebView2;
            core.CookieManager.DeleteAllCookies();
            core.NavigationCompleted += async (_, _) => await CheckAsync();
            core.Navigate(LoginCookies.SignInUrl.AbsoluteUri);
            StatusText.Visibility = Visibility.Collapsed;
            _poll.Start();
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            Finish(new BrowserLoginResult(BrowserLoginOutcome.RuntimeMissing, [], ex.Message));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            Finish(new BrowserLoginResult(BrowserLoginOutcome.Failed, [], ex.Message));
        }
    }

    private async Task CheckAsync()
    {
        if (_checking || _finishing || _closed || _browser?.CoreWebView2 is not { } core)
        {
            return;
        }

        _checking = true;
        try
        {
            if (!LoginCookies.IsSignedIn(await ReadAsync(core, "https://www.youtube.com/")))
            {
                return;
            }

            _finishing = true;
            _poll.Stop();
            StatusText.Text = _localization[nameof(Strings.Login_Finishing)];
            StatusText.Visibility = Visibility.Visible;
            BrowserHost.Visibility = Visibility.Hidden;
            await Task.Delay(SettleDelay);
            if (_closed)
            {
                return;
            }

            // Every cookie of the profile (an empty URI), then only youtube.com's: the login window's cookies on
            // accounts.youtube.com are host-only, so the www.youtube.com list would miss them.
            var cookies = LoginCookies.YouTubeOnly(await ReadAsync(core, string.Empty));
            core.CookieManager.DeleteAllCookies();
            Finish(new BrowserLoginResult(BrowserLoginOutcome.SignedIn, cookies));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            if (_finishing)
            {
                Finish(new BrowserLoginResult(BrowserLoginOutcome.Failed, [], ex.Message));
            }
        }
        finally
        {
            _checking = false;
        }
    }

    private static async Task<IReadOnlyList<CookieInfo>> ReadAsync(CoreWebView2 core, string uri)
    {
        var cookies = await core.CookieManager.GetCookiesAsync(uri);
        return [.. cookies.Select(c => new CookieInfo(
            c.Domain, c.Path, c.Name, c.Value, c.IsSecure, c.IsHttpOnly,
            c.IsSession ? null : new DateTimeOffset(c.Expires.ToUniversalTime())))];
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    /// <summary>The footer's "Import cookies.txt…" link: picks the file and closes; the caller imports it.</summary>
    private void OnImport(object sender, RoutedEventArgs e)
    {
        if (_finishing)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = _localization[nameof(Strings.Account_ImportFilter)], CheckFileExists = true };
        if (dialog.ShowDialog(this) == true)
        {
            Finish(new BrowserLoginResult(BrowserLoginOutcome.ImportFile, [], ImportPath: dialog.FileName));
        }
    }

    private void Finish(BrowserLoginResult result)
    {
        _result.TrySetResult(result);
        if (!_closed)
        {
            Close();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _poll.Stop();
        _browser?.Dispose();
        _browser = null;
        _profileUse?.Dispose();
        _result.TrySetResult(BrowserLoginResult.Cancelled);
    }
}

/// <summary>Shows one <see cref="LoginWindow"/> at a time over the active window.</summary>
public sealed class WebView2BrowserLogin(WebViewProfile profile, LocalizationService localization) : IBrowserLogin
{
    private LoginWindow? _window;

    public Task<BrowserLoginResult> SignInAsync()
    {
        if (_window is not null)
        {
            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }

            _window.Activate();
            return _window.Result;
        }

        var window = new LoginWindow(profile, localization);
        window.Closed += (_, _) => _window = null;

        // No owner: an owned window would close with the Settings window it was opened from.
        _window = window;
        window.Show();
        return window.Result;
    }

    public Task<bool> DeleteProfileAsync() => profile.DeleteAsync();
}
