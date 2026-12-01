using System.IO;
using System.Net;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Contracts.Auth;
using YoutubeDownloadHelper.Contracts.Events;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>
/// Settings → Account and the status bar's login (PLAN.md §5.7, §7.2): log in through the (fake) login window, import a
/// cookies.txt, log out; the toast's login request. No WebView2 and no Google account.
/// </summary>
public sealed class AccountSettingsViewModelTests : IAsyncDisposable
{
    private const string PutCookies = "PUT /api/v1/auth/cookies ";

    private readonly ShellHarness _shell = new();
    private readonly FakeBrowserLogin _browser = new();
    private readonly SettingsViewModel _settings;

    public AccountSettingsViewModelTests()
    {
        _settings = SettingsViewModel.Create(SettingsViewModelTests.Services(
            _shell, new FakeAutostart(), new CloseToTraySetting(_shell.Preferences, _shell.Session), _browser));
    }

    private AccountSettingsViewModel Page => _settings.Pages.OfType<AccountSettingsViewModel>().Single();

    private IReadOnlyList<string> AuthBodies => [.. _shell.Engine.Bodies.Where(b => b.Contains("/auth/", StringComparison.Ordinal))];

    public async ValueTask DisposeAsync()
    {
        _settings.Dispose();
        await _shell.DisposeAsync();
    }

    [Fact]
    public async Task The_status_follows_the_engines_login()
    {
        await _shell.StartAndWaitAsync();
        await _shell.Until(() => Page.StatusText == "Giriş yapılmadı");

        _shell.Engine.Publish(EventTypes.AuthChanged, new AuthChangedData(new AuthInfo(AuthStatus.Valid, "İlkay")));
        await _shell.Until(() => Page.StatusText == "İlkay olarak giriş yapıldı");

        _shell.Engine.Publish(EventTypes.AuthChanged, new AuthChangedData(new AuthInfo(AuthStatus.Expired)));
        await _shell.Until(() => Page.StatusText == "Girişin süresi doldu");
    }

    [Fact]
    public async Task Log_in_stores_the_login_windows_cookies()
    {
        await _shell.StartAndWaitAsync();

        await Page.LogInCommand.ExecuteAsync(null);

        Assert.Equal(1, _browser.SignIns);
        var body = Assert.Single(AuthBodies);
        Assert.StartsWith(PutCookies, body, StringComparison.Ordinal);
        Assert.Contains("\"LOGIN_INFO\"", body, StringComparison.Ordinal);
        Assert.Contains("\"SAPISID\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("netscape", body, StringComparison.Ordinal);
        Assert.Equal("YouTube'a giriş yapıldı.", Page.Message);
        Assert.False(Page.MessageIsError);
        await _shell.Until(() => Page.StatusText == "Giriş yapıldı");
    }

    [Fact]
    public async Task A_closed_login_window_changes_nothing()
    {
        await _shell.StartAndWaitAsync();
        _browser.Result = BrowserLoginResult.Cancelled;

        await Page.LogInCommand.ExecuteAsync(null);

        Assert.Empty(AuthBodies);
        Assert.Null(Page.Message);
        Assert.True(Page.CanRun);
    }

    [Theory]
    [InlineData(BrowserLoginOutcome.RuntimeMissing, "Account_RuntimeMissing")]
    [InlineData(BrowserLoginOutcome.Failed, "Account_LoginFailed")]
    public async Task A_login_window_that_cannot_open_points_to_the_import(BrowserLoginOutcome outcome, string key)
    {
        await _shell.StartAndWaitAsync();
        _browser.Result = new BrowserLoginResult(outcome, [], "boom");

        await Page.LogInCommand.ExecuteAsync(null);

        Assert.Empty(AuthBodies);
        Assert.Equal(_shell.Localization[key], Page.Message);
        Assert.Contains("cookies.txt", Page.Message, StringComparison.Ordinal);
        Assert.True(Page.MessageIsError);
    }

    [Fact]
    public async Task The_engines_refusal_is_shown_in_the_ui_language()
    {
        await _shell.StartAndWaitAsync();
        _shell.Engine.AuthError = (HttpStatusCode.UnprocessableEntity, AuthCodes.NoYouTubeCookies);

        await Page.LogInCommand.ExecuteAsync(null);

        Assert.Equal("Çerezlerin arasında youtube.com çerezi yok.", Page.Message);
        Assert.True(Page.MessageIsError);
    }

    [Fact]
    public async Task Without_an_engine_the_login_window_does_not_open()
    {
        await Page.LogInCommand.ExecuteAsync(null);

        Assert.Equal(0, _browser.SignIns);
        Assert.Equal(_shell.Localization["Notice_EngineUnreachable"], Page.Message);
    }

    [Fact]
    public async Task A_second_login_shows_the_open_window_and_waits_for_it()
    {
        await _shell.StartAndWaitAsync();
        var window = new TaskCompletionSource<BrowserLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _browser.Pending = window;
        var account = new AccountService(_shell.Session, _browser, _shell.Localization);

        var first = account.LogInAsync();
        var second = account.LogInAsync();

        Assert.Same(first, second);
        Assert.Equal(2, _browser.SignIns);
        Assert.True(account.IsBusy);
        window.SetResult(new BrowserLoginResult(BrowserLoginOutcome.SignedIn, FakeBrowserLogin.SignedInCookies));
        Assert.True(await first);
        Assert.Single(AuthBodies);
        Assert.False(account.IsBusy);
    }

    [Fact]
    public async Task The_login_expired_toast_opens_the_login_window()
    {
        await _shell.StartAndWaitAsync();
        var events = new AppEvents();
        var shown = 0;
        events.ShowWindowRequested += (_, _) => shown++;
        _ = new AccountService(_shell.Session, _browser, _shell.Localization, events);

        events.RequestLogin();

        await Eventually.True(() => AuthBodies.Count == 1, "The toast's login did not store cookies.");
        Assert.Equal(1, _browser.SignIns);
        Assert.Equal(1, shown);
    }

    [Fact]
    public async Task Import_sends_the_chosen_cookies_txt()
    {
        await _shell.StartAndWaitAsync();
        var file = Path.Combine(_shell.DataRoot, "çerezler.txt");
        await File.WriteAllTextAsync(file, "# Netscape HTTP Cookie File\n.youtube.com\tTRUE\t/\tTRUE\t0\tSID\tx\n.youtube.com\tTRUE\t/\tTRUE\t0\tHSID\ty\nnot a cookie\n", TestContext.Current.CancellationToken);
        _shell.Prompts.FileAnswer = file;
        _shell.Engine.SkippedLines = [4];

        await Page.ImportCommand.ExecuteAsync(null);

        var body = Assert.Single(AuthBodies);
        Assert.StartsWith(PutCookies, body, StringComparison.Ordinal);
        Assert.Contains("\"netscape\"", body, StringComparison.Ordinal);
        Assert.Contains("HSID", body, StringComparison.Ordinal);
        Assert.Equal("2 çerez içe aktarıldı. Çerez olmayan satırlar atlandı: 4.", Page.Message);
        Assert.Equal(0, _browser.SignIns);
    }

    [Fact]
    public async Task The_login_windows_import_link_imports_the_chosen_file()
    {
        // #105: the login window's footer link closes it with the file the user picked.
        await _shell.StartAndWaitAsync();
        var file = Path.Combine(_shell.DataRoot, "cookies.txt");
        await File.WriteAllTextAsync(file, "# Netscape HTTP Cookie File\n.youtube.com\tTRUE\t/\tTRUE\t0\tSID\tx\n", TestContext.Current.CancellationToken);
        _browser.Result = new BrowserLoginResult(BrowserLoginOutcome.ImportFile, [], ImportPath: file);

        await Page.LogInCommand.ExecuteAsync(null);

        var body = Assert.Single(AuthBodies);
        Assert.StartsWith(PutCookies, body, StringComparison.Ordinal);
        Assert.Contains("\"netscape\"", body, StringComparison.Ordinal);
        Assert.False(Page.MessageIsError);
    }

    [Fact]
    public async Task A_cancelled_or_unreadable_import_sends_nothing()
    {
        await _shell.StartAndWaitAsync();

        await Page.ImportCommand.ExecuteAsync(null);
        Assert.Null(Page.Message);

        _shell.Prompts.FileAnswer = Path.Combine(_shell.DataRoot, "yok.txt");
        await Page.ImportCommand.ExecuteAsync(null);

        Assert.Empty(AuthBodies);
        Assert.StartsWith("Dosya okunamadı: ", Page.Message, StringComparison.Ordinal);
        Assert.True(Page.MessageIsError);
    }

    [Fact]
    public async Task Log_out_asks_then_deletes_the_cookies_and_the_browser_profile()
    {
        await _shell.StartAndWaitAsync();
        _shell.Prompts.Answer = false;

        await Page.LogOutCommand.ExecuteAsync(null);

        Assert.Single(_shell.Prompts.Asked);
        Assert.Empty(AuthBodies);
        Assert.Equal(0, _browser.ProfileDeletes);

        _shell.Prompts.Answer = true;
        await Page.LogOutCommand.ExecuteAsync(null);

        Assert.Equal(["DELETE /api/v1/auth/cookies"], AuthBodies);
        Assert.Equal(1, _browser.ProfileDeletes);
        Assert.Equal("Çıkış yapıldı.", Page.Message);
    }

    [Fact]
    public async Task Log_out_says_so_when_the_profile_stays()
    {
        await _shell.StartAndWaitAsync();
        _browser.DeleteSucceeds = false;

        await Page.LogOutCommand.ExecuteAsync(null);

        Assert.Equal(_shell.Localization["Account_ProfileNotDeleted"], Page.Message);
        Assert.True(Page.MessageIsError);
    }

    [Fact]
    public async Task Log_out_keeps_the_profile_when_the_engine_refuses()
    {
        await _shell.StartAndWaitAsync();
        _shell.Engine.AuthError = (HttpStatusCode.InternalServerError, "api.internal");

        await Page.LogOutCommand.ExecuteAsync(null);

        Assert.Equal(0, _browser.ProfileDeletes);
        Assert.True(Page.MessageIsError);
    }

    [Fact]
    public async Task The_status_bar_offers_a_login_when_not_logged_in_or_expired()
    {
        var account = new AccountService(_shell.Session, _browser, _shell.Localization);
        var vm = new MainWindowViewModel(
            _shell.Session, _shell.Localization, _shell.Languages, new NoDiagnosticsExporter(), _shell.Shell, _shell.Paths,
            _shell.Queue, _shell.Details, _shell.AddDialog, new NoSettingsWindow(), ShellHarness.SupervisorOptions, account: account);
        Assert.False(vm.ShowAuth);

        await _shell.StartAndWaitAsync();
        await _shell.Until(() => vm.ShowAuth && vm.ShowLogInLink);
        Assert.Equal("YouTube: Giriş yapılmadı", _shell.Read(() => vm.AuthText));

        _shell.Engine.Publish(EventTypes.AuthChanged, new AuthChangedData(new AuthInfo(AuthStatus.Valid)));
        await _shell.Until(() => !vm.ShowLogInLink && vm.AuthText == "YouTube: Giriş yapıldı");

        _shell.Engine.Publish(EventTypes.AuthChanged, new AuthChangedData(new AuthInfo(AuthStatus.Expired)));
        await _shell.Until(() => vm.ShowLogInLink && vm.AuthText == "YouTube: Girişin süresi doldu");

        await vm.LogInCommand.ExecuteAsync(null);
        Assert.Equal(1, _browser.SignIns);
        Assert.Single(AuthBodies);
    }
}
