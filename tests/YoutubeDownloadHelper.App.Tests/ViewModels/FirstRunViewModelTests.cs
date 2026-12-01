using System.IO;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Settings;
using YoutubeDownloadHelper.Contracts.Tools;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>
/// The first-run wizard (PLAN.md §7.2): the page flow, what each page applies on Next, the skip paths, and the WebView2
/// runtime install before the login, on a fake engine, a fake login window and a fake runtime.
/// </summary>
public sealed class FirstRunViewModelTests : IAsyncDisposable
{
    private readonly ShellHarness _shell = new();
    private readonly FakeAutostart _autostart = new();
    private readonly FakeBrowserLogin _browser = new();
    private readonly FakeWebView2Runtime _runtime = new();
    private readonly FirstRunViewModel _vm;

    public FirstRunViewModelTests()
    {
        _vm = new FirstRunViewModel(Services(_shell, _autostart, _browser, _runtime));
    }

    public static FirstRunServices Services(ShellHarness shell, IAutostart autostart, IBrowserLogin browser, IWebView2Runtime runtime) => new(
        shell.Session,
        shell.Localization,
        shell.Languages,
        autostart,
        shell.Prompts,
        new AccountService(shell.Session, browser, shell.Localization),
        runtime,
        shell.Preferences);

    private IReadOnlyList<string> Patches => [.. _shell.Engine.Bodies.Where(b => b.StartsWith("PATCH /api/v1/settings", StringComparison.Ordinal))];

    public async ValueTask DisposeAsync()
    {
        _vm.Dispose();
        await _shell.DisposeAsync();
    }

    [Fact]
    public void It_starts_on_the_language_page_and_lists_the_pages_in_order()
    {
        Assert.Equal(
            ["Dil / Language", "Hoş geldiniz", "İndirme klasörü", "Araçlar", "YouTube girişi", "Windows ile başlat", "Hazır"],
            _vm.Pages.Select(p => p.Title));
        Assert.IsType<LanguagePageViewModel>(_vm.CurrentPage);
        Assert.Equal("Adım 1 / 7", _vm.StepText);
        Assert.False(_vm.BackCommand.CanExecute(null));
        Assert.False(_vm.SkipCommand.CanExecute(null));
        Assert.True(_vm.NextCommand.CanExecute(null));
    }

    [Fact]
    public async Task Picking_a_language_switches_the_wizard_at_once()
    {
        var page = Assert.IsType<LanguagePageViewModel>(_vm.CurrentPage);
        var changed = new List<string?>();
        _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        page.SelectedLanguage = page.Languages.Single(l => l.Code == UiLanguages.English);
        await page.LastSwitch;

        Assert.Equal(UiLanguages.English, _shell.Localization.Language);
        Assert.Equal("Step 1 of 7", _vm.StepText);
        Assert.Contains(nameof(FirstRunViewModel.StepText), changed);
        Assert.Equal("Welcome", _vm.Pages[1].Title);
        Assert.Equal(UiLanguages.English, _shell.Preferences.Load().UiLanguage);
    }

    [Fact]
    public async Task Next_through_every_page_applies_the_defaults_and_stores_that_it_ran()
    {
        await _shell.StartAndWaitAsync();
        Assert.True(FirstRunViewModel.IsNeeded(_shell.Preferences));
        var completed = 0;
        _vm.Completed += (_, _) => completed++;

        while (completed == 0)
        {
            var before = _vm.Index;
            await Folder.LastLoad;
            await _vm.NextCommand.ExecuteAsync(null);
            Assert.True(completed == 1 || _vm.Index == before + 1, $"Next stayed on {_vm.CurrentPage.Key}: {_vm.CurrentPage.Message}");
        }

        Assert.True(_vm.IsLastPage);
        Assert.Empty(Patches);
        Assert.Equal([true], _autostart.Sets);
        Assert.Equal(0, _browser.SignIns);
        Assert.False(FirstRunViewModel.IsNeeded(_shell.Preferences));
    }

    [Fact]
    public async Task Back_returns_to_the_previous_page()
    {
        await GoToAsync<FolderPageViewModel>();

        _vm.BackCommand.Execute(null);

        Assert.IsType<WelcomePageViewModel>(_vm.CurrentPage);
        Assert.Equal("Adım 2 / 7", _vm.StepText);
    }

    [Fact]
    public async Task The_folder_page_shows_the_engines_folder_and_saves_a_new_one()
    {
        await GoToAsync<FolderPageViewModel>();
        Assert.Equal(_shell.Engine.Settings.DownloadFolder, Folder.DownloadFolder);
        Assert.True(_vm.SkipCommand.CanExecute(null));

        var folder = Path.Combine(_shell.DataRoot, "İndirilenler");
        _shell.Prompts.FolderAnswer = folder;
        Folder.BrowseCommand.Execute(null);
        await _vm.NextCommand.ExecuteAsync(null);

        Assert.IsType<ToolsPageViewModel>(_vm.CurrentPage);
        var patch = Assert.Single(Patches);
        Assert.Contains("\"downloadFolder\"", patch, StringComparison.Ordinal);
        Assert.Equal(folder, _shell.Engine.Settings.DownloadFolder);
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative\\folder")]
    public async Task An_invalid_folder_keeps_the_page(string folder)
    {
        await GoToAsync<FolderPageViewModel>();
        Folder.DownloadFolder = folder;

        await _vm.NextCommand.ExecuteAsync(null);

        Assert.IsType<FolderPageViewModel>(_vm.CurrentPage);
        Assert.Equal(_shell.Localization[nameof(Resources.Strings.Settings_InvalidFolder)], Folder.Message);
        Assert.True(Folder.MessageIsError);
        Assert.Empty(Patches);
    }

    [Fact]
    public async Task Skipping_the_folder_page_keeps_the_engines_folder()
    {
        await GoToAsync<FolderPageViewModel>();
        Folder.DownloadFolder = Path.Combine(_shell.DataRoot, "elsewhere");

        _vm.SkipCommand.Execute(null);

        Assert.IsType<ToolsPageViewModel>(_vm.CurrentPage);
        Assert.Empty(Patches);
    }

    [Fact]
    public async Task The_tools_page_shows_each_install_live()
    {
        _shell.Engine.Blocks = [QueueBlock.ToolsMissing];
        await GoToAsync<ToolsPageViewModel>();
        var page = (ToolsPageViewModel)_vm.CurrentPage;
        Assert.Equal(["yt-dlp", "Deno", "FFmpeg"], page.Tools.Select(t => t.Name));
        Assert.False(page.IsReady);
        Assert.Equal("Devam edebilirsiniz; kurulum arka planda sürer.", page.Summary);
        Assert.True(_vm.NextCommand.CanExecute(null));

        _shell.Engine.Publish(EventTypes.ToolInstall, new ToolInstallData(ToolNames.YtDlp, "2026.11.20", ToolInstallStatus.Downloading, 50, 200, null));
        await _shell.Until(() => Row(page, ToolNames.YtDlp).Status == "İndiriliyor… %25");
        Assert.Equal(25, Row(page, ToolNames.YtDlp).Percent);

        _shell.Engine.Publish(EventTypes.ToolInstall, new ToolInstallData(ToolNames.Deno, "2.6.0", ToolInstallStatus.Verifying, null, null, null));
        _shell.Engine.Publish(EventTypes.ToolInstall, new ToolInstallData(
            ToolNames.Ffmpeg, null, ToolInstallStatus.Failed, null, null, new EngineMessage(ToolCodes.ChecksumMismatch, "Checksum mismatch")));
        await _shell.Until(() => Row(page, ToolNames.Ffmpeg).IsFailed);
        Assert.Equal("Doğrulanıyor…", Row(page, ToolNames.Deno).Status);
        Assert.Equal(_shell.Localization.Localize(new EngineMessage(ToolCodes.ChecksumMismatch, "Checksum mismatch")), Row(page, ToolNames.Ffmpeg).Status);

        _shell.Engine.Publish(EventTypes.ToolsChanged, new ToolsChangedData(
            [new ToolInfo(ToolNames.YtDlp, "2026.11.20", true), new ToolInfo(ToolNames.Deno, "2.6.0", true), new ToolInfo(ToolNames.Ffmpeg, "2026-11-20-0000", true)],
            Ready: true));
        await _shell.Until(() => page.IsReady);
        Assert.Equal("Tüm araçlar hazır.", page.Summary);
        Assert.Equal("Yüklü (2026.11.20)", Row(page, ToolNames.YtDlp).Status);

        // The failure stays until the next attempt.
        Assert.True(Row(page, ToolNames.Ffmpeg).IsFailed);
    }

    [Fact]
    public async Task Try_again_asks_the_engine_to_check_the_tools()
    {
        await GoToAsync<ToolsPageViewModel>();
        var page = (ToolsPageViewModel)_vm.CurrentPage;
        _shell.Engine.Publish(EventTypes.ToolInstall, new ToolInstallData(ToolNames.Deno, null, ToolInstallStatus.Failed, null, null, null));
        await _shell.Until(() => Row(page, ToolNames.Deno).IsFailed);

        await page.RetryCommand.ExecuteAsync(null);

        Assert.Contains("POST /api/v1/tools/check", _shell.Engine.Bodies);
        Assert.False(Row(page, ToolNames.Deno).IsFailed);
        Assert.Null(page.Message);
    }

    [Fact]
    public async Task Log_in_signs_in_through_the_login_window()
    {
        await GoToAsync<LoginPageViewModel>();
        var page = (LoginPageViewModel)_vm.CurrentPage;
        Assert.False(page.RuntimeMissing);
        Assert.Equal("Giriş yapılmadı", page.StatusText);

        await page.LogInCommand.ExecuteAsync(null);

        Assert.Equal(1, _browser.SignIns);
        Assert.Equal(0, _runtime.Installs);
        Assert.Equal("YouTube'a giriş yapıldı.", page.Message);
        Assert.False(page.MessageIsError);
    }

    [Fact]
    public async Task Log_in_installs_a_missing_WebView2_runtime_first()
    {
        _runtime.Installed = false;
        await GoToAsync<LoginPageViewModel>();
        var page = (LoginPageViewModel)_vm.CurrentPage;
        Assert.True(page.RuntimeMissing);

        await page.LogInCommand.ExecuteAsync(null);

        Assert.Equal(1, _runtime.Installs);
        Assert.False(page.RuntimeMissing);
        Assert.Equal(1, _browser.SignIns);
        Assert.False(page.MessageIsError);
    }

    [Theory]
    [InlineData(WebView2InstallOutcome.DownloadFailed, "FirstRun_RuntimeDownloadFailed")]
    [InlineData(WebView2InstallOutcome.InstallFailed, "FirstRun_RuntimeInstallFailed")]
    public async Task A_failed_runtime_install_does_not_open_the_login_window(WebView2InstallOutcome outcome, string key)
    {
        _runtime.Installed = false;
        _runtime.InstallResult = outcome;
        await GoToAsync<LoginPageViewModel>();
        var page = (LoginPageViewModel)_vm.CurrentPage;

        await page.LogInCommand.ExecuteAsync(null);

        Assert.Equal(0, _browser.SignIns);
        Assert.True(page.RuntimeMissing);
        Assert.Equal(_shell.Localization[key], page.Message);
        Assert.True(page.MessageIsError);
        Assert.True(page.LogInCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_login_can_be_skipped()
    {
        _runtime.Installed = false;
        await GoToAsync<LoginPageViewModel>();
        Assert.True(_vm.SkipCommand.CanExecute(null));

        _vm.SkipCommand.Execute(null);

        Assert.IsType<AutostartPageViewModel>(_vm.CurrentPage);
        Assert.Equal(0, _browser.SignIns);
        Assert.Equal(0, _runtime.Installs);
    }

    [Theory]
    [InlineData(false, false, new bool[0])]
    [InlineData(false, true, new[] { false })]
    [InlineData(true, false, new[] { true })]
    [InlineData(true, true, new bool[0])]
    public async Task Start_with_Windows_is_set_only_when_it_changes(bool choice, bool enabledBefore, bool[] sets)
    {
        _autostart.Enabled = enabledBefore;
        await GoToAsync<AutostartPageViewModel>();
        ((AutostartPageViewModel)_vm.CurrentPage).StartWithWindows = choice;

        await _vm.NextCommand.ExecuteAsync(null);

        Assert.IsType<DonePageViewModel>(_vm.CurrentPage);
        Assert.Equal(sets, _autostart.Sets);
    }

    [Fact]
    public async Task Start_with_Windows_that_cannot_be_set_keeps_the_page()
    {
        _autostart.Fails = true;
        await GoToAsync<AutostartPageViewModel>();

        await _vm.NextCommand.ExecuteAsync(null);

        Assert.IsType<AutostartPageViewModel>(_vm.CurrentPage);
        Assert.Equal(_shell.Localization[nameof(Resources.Strings.Settings_AutostartFailed)], _vm.CurrentPage.Message);

        _vm.SkipCommand.Execute(null);
        Assert.IsType<DonePageViewModel>(_vm.CurrentPage);
    }

    [Fact]
    public async Task The_done_page_says_when_the_tools_are_still_installing()
    {
        _shell.Engine.Blocks = [QueueBlock.ToolsMissing];
        await GoToAsync<DonePageViewModel>();

        Assert.True(((DonePageViewModel)_vm.CurrentPage).ToolsPending);
        Assert.False(_vm.SkipCommand.CanExecute(null));
    }

    [Fact]
    public void Closing_the_wizard_counts_as_done()
    {
        Assert.True(FirstRunViewModel.IsNeeded(_shell.Preferences));

        Assert.True(_vm.MarkCompleted());

        Assert.False(FirstRunViewModel.IsNeeded(_shell.Preferences));
        Assert.True(_shell.Preferences.Load().FirstRunCompleted);
    }

    private FolderPageViewModel Folder => _vm.Pages.OfType<FolderPageViewModel>().Single();

    private static ToolProgressRow Row(ToolsPageViewModel page, string tool) => page.Tools.Single(t => t.Tool == tool);

    /// <summary>Starts the shell and moves to the page with Next (Skip on the optional pages after the folder).</summary>
    private async Task GoToAsync<TPage>()
        where TPage : FirstRunPageViewModel
    {
        await _shell.StartAndWaitAsync();
        while (_vm.CurrentPage is not TPage)
        {
            await Folder.LastLoad;
            var before = _vm.Index;
            if (_vm.CurrentPage is LoginPageViewModel or AutostartPageViewModel)
            {
                _vm.SkipCommand.Execute(null);
            }
            else
            {
                await _vm.NextCommand.ExecuteAsync(null);
            }

            Assert.True(_vm.Index == before + 1, $"Stayed on {_vm.CurrentPage.Key}: {_vm.CurrentPage.Message}");
        }

        if (_vm.CurrentPage is FolderPageViewModel)
        {
            await Folder.LastLoad;
        }
    }
}
