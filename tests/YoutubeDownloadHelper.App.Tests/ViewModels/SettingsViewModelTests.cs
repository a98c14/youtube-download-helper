using System.IO;
using System.Net;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>The Settings window: loading the engine's settings, validation, and saving them (engine and app).</summary>
public sealed class SettingsViewModelTests : IAsyncDisposable
{
    private const string SettingsPatch = "PATCH /api/v1/settings ";

    private readonly ShellHarness _shell = new();
    private readonly FakeAutostart _autostart = new();
    private readonly CloseToTraySetting _closeToTray;
    private readonly SettingsViewModel _vm;

    public SettingsViewModelTests()
    {
        _closeToTray = new CloseToTraySetting(_shell.Preferences, _shell.Session);
        _vm = SettingsViewModel.Create(Services(_shell, _autostart, _closeToTray));
    }

    private GeneralSettingsViewModel General => _vm.Pages.OfType<GeneralSettingsViewModel>().Single();

    private DownloadsSettingsViewModel Downloads => _vm.Pages.OfType<DownloadsSettingsViewModel>().Single();

    private AdvancedSettingsViewModel Advanced => _vm.Pages.OfType<AdvancedSettingsViewModel>().Single();

    public async ValueTask DisposeAsync()
    {
        _vm.Dispose();
        await _shell.DisposeAsync();
    }

    public static SettingsServices Services(
        ShellHarness shell,
        IAutostart autostart,
        CloseToTraySetting closeToTray,
        IBrowserLogin? browser = null,
        UpdateService? updates = null,
        IDiagnosticsExporter? diagnostics = null) => new(
        shell.Session, shell.Localization, shell.Languages, closeToTray, autostart, shell.Prompts, shell.Shell,
        diagnostics ?? new NoDiagnosticsExporter(), shell.Paths, TimeProvider.System,
        new AccountService(shell.Session, browser ?? new NoBrowserLogin(), shell.Localization),
        updates ?? new UpdateService(new FakeAppUpdater(), shell.Session, new AppEvents()));

    [Fact]
    public void It_lists_the_pages_in_order()
    {
        Assert.Equal(["Genel", "İndirmeler", "Hesap", "Güncellemeler", "Gelişmiş"], _vm.Pages.Select(p => p.Title));
        Assert.Same(General, _vm.SelectedPage);
        Assert.False(_vm.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task It_loads_the_engines_settings_and_the_apps_own()
    {
        await _shell.StartAndWaitAsync();
        _shell.Engine.Settings = _shell.Engine.Settings with
        {
            DownloadFolder = @"D:\İndirilenler",
            DefaultPresetId = "audio-mp3",
            ApiPort = 50000,
            KeepDownloadingAfterExit = true,
            CloseToTray = false,
        };
        _autostart.Enabled = true;

        await _vm.LoadAsync();

        Assert.True(_vm.IsLoaded);
        Assert.Null(_vm.Message);
        Assert.Equal(@"D:\İndirilenler", General.DownloadFolder);
        Assert.True(General.StartWithWindows);
        Assert.False(General.CloseToTray);
        Assert.True(General.KeepDownloadingAfterExit);
        Assert.Equal(UiLanguages.Turkish, General.SelectedLanguage.Code);
        Assert.Equal("audio-mp3", Downloads.SelectedPreset?.Id);
        Assert.Equal("50000", Advanced.ApiPort);
        Assert.Equal("Şu anki: 47815", Advanced.CurrentPortText);
        Assert.True(_vm.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Without_an_engine_it_says_so_and_cannot_save()
    {
        await _vm.LoadAsync();

        Assert.False(_vm.IsLoaded);
        Assert.Equal(_shell.Localization["Notice_EngineUnreachable"], _vm.Message);
        Assert.False(_vm.OkCommand.CanExecute(null));
    }

    [Fact]
    public async Task Apply_sends_only_what_changed_and_applies_the_apps_own_settings()
    {
        await _shell.StartAndWaitAsync();
        await _vm.LoadAsync();
        await _closeToTray.LastSync;
        _shell.Engine.ClearBodies();

        General.DownloadFolder = @" E:\Videolar ";
        General.CloseToTray = false;
        General.StartWithWindows = true;
        Downloads.SelectedPreset = Downloads.Presets.Single(p => p.Id == "720p");
        Advanced.ApiPort = "50001";
        await _vm.ApplyCommand.ExecuteAsync(null);

        Assert.Null(_vm.Message);
        Assert.Equal(
            [SettingsPatch + """{"downloadFolder":"E:\\Videolar","defaultPresetId":"720p","apiPort":50001,"closeToTray":false}"""],
            _shell.Engine.Bodies);
        Assert.False(_closeToTray.Value);
        Assert.False(_shell.Preferences.Load().CloseToTray);
        Assert.Equal([true], _autostart.Sets);

        // Saved values are the new baseline: nothing more to send.
        _shell.Engine.ClearBodies();
        await _vm.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(_shell.Engine.Bodies);
        Assert.Equal([true], _autostart.Sets);
        Assert.Equal(@"E:\Videolar", General.DownloadFolder);
    }

    [Fact]
    public async Task Save_a_transcript_loads_from_the_engine_and_is_sent_when_changed()
    {
        await _shell.StartAndWaitAsync();
        _shell.Engine.Settings = _shell.Engine.Settings with { SaveTranscript = true };
        await _vm.LoadAsync();
        await _closeToTray.LastSync;
        Assert.True(Downloads.SaveTranscript);
        _shell.Engine.ClearBodies();

        await _vm.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(_shell.Engine.Bodies);

        Downloads.SaveTranscript = false;
        await _vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal([SettingsPatch + """{"saveTranscript":false}"""], _shell.Engine.Bodies);
        Assert.False(_shell.Engine.Settings.SaveTranscript);
    }

    [Fact]
    public async Task Ok_closes_after_saving()
    {
        await _shell.StartAndWaitAsync();
        await _vm.LoadAsync();
        var completed = 0;
        _vm.Completed += (_, _) => completed++;

        General.KeepDownloadingAfterExit = true;
        await _vm.OkCommand.ExecuteAsync(null);

        Assert.Equal(1, completed);
        Assert.True(_shell.Engine.Settings.KeepDownloadingAfterExit);
    }

    [Fact]
    public async Task The_language_switches_live_and_the_pages_follow()
    {
        await _shell.StartAndWaitAsync();
        await _vm.LoadAsync();
        await _shell.Languages.LastSync;
        Downloads.SelectedPreset = Downloads.Presets.Single(p => p.Id == "audio-m4a");
        _shell.Engine.ClearBodies();

        General.SelectedLanguage = General.Languages.Single(l => l.Code == UiLanguages.English);
        await _vm.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(UiLanguages.English, _shell.Localization.Language);
        Assert.Equal(UiLanguages.English, _shell.Engine.Settings.UiLanguage);
        Assert.Equal(UiLanguages.English, _shell.Preferences.Load().UiLanguage);
        Assert.Equal("General", General.Title);
        Assert.Equal("audio-m4a", Downloads.SelectedPreset?.Id);
        Assert.Equal("Audio only (M4A)", Downloads.SelectedPreset?.Name);
        Assert.EndsWith(@"\Channel name\" + Path.GetFileName(Downloads.FilenamePreview), Downloads.FilenamePreview, StringComparison.Ordinal);
        Assert.EndsWith(" - Video title.m4a", Downloads.FilenamePreview, StringComparison.Ordinal);
        Assert.Equal(UiLanguages.English, General.SelectedLanguage.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Videolar")]
    [InlineData("C:Videolar")]
    [InlineData("D:\\a\u0001b")]
    public async Task An_invalid_folder_is_not_sent(string folder)
    {
        await _shell.StartAndWaitAsync();
        await _vm.LoadAsync();
        _vm.SelectedPage = Advanced;
        _shell.Engine.ClearBodies();

        General.DownloadFolder = folder;
        await _vm.OkCommand.ExecuteAsync(null);

        Assert.Equal(_shell.Localization["Settings_InvalidFolder"], _vm.Message);
        Assert.Same(General, _vm.SelectedPage);
        Assert.Empty(_shell.Engine.Bodies);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-1")]
    [InlineData("٤٧٨١٥")]
    public async Task An_invalid_port_is_not_sent(string port)
    {
        await _shell.StartAndWaitAsync();
        await _vm.LoadAsync();
        _shell.Engine.ClearBodies();

        Advanced.ApiPort = port;
        await _vm.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(_shell.Localization["Settings_InvalidPort"], _vm.Message);
        Assert.Same(Advanced, _vm.SelectedPage);
        Assert.Empty(_shell.Engine.Bodies);
    }

    [Fact]
    public async Task An_engine_error_is_shown_and_the_apps_own_settings_stay()
    {
        await _shell.StartAndWaitAsync();
        await _vm.LoadAsync();
        await _closeToTray.LastSync;
        _shell.Engine.SettingsError = (HttpStatusCode.BadRequest, "api.invalidParameter");
        var completed = 0;
        _vm.Completed += (_, _) => completed++;

        General.CloseToTray = false;
        General.StartWithWindows = true;
        await _vm.OkCommand.ExecuteAsync(null);

        Assert.NotNull(_vm.Message);
        Assert.Equal(0, completed);
        Assert.True(_closeToTray.Value);
        Assert.Empty(_autostart.Sets);
    }

    [Fact]
    public async Task A_failed_autostart_write_is_reported()
    {
        await _shell.StartAndWaitAsync();
        await _vm.LoadAsync();
        _autostart.Fails = true;
        var completed = 0;
        _vm.Completed += (_, _) => completed++;

        General.StartWithWindows = true;
        await _vm.OkCommand.ExecuteAsync(null);

        Assert.Equal(_shell.Localization["Settings_AutostartFailed"], _vm.Message);
        Assert.Equal(0, completed);
    }

    [Fact]
    public async Task Browse_takes_the_picked_folder()
    {
        await _shell.StartAndWaitAsync();
        await _vm.LoadAsync();
        _shell.Prompts.FolderAnswer = @"F:\Seçilen";

        General.BrowseFolderCommand.Execute(null);

        Assert.Equal(@"F:\Seçilen", General.DownloadFolder);
    }

    [Theory]
    [InlineData("best", "mkv")]
    [InlineData("1080p", "mp4")]
    [InlineData("720p", "mp4")]
    [InlineData("audio-m4a", "m4a")]
    [InlineData("audio-mp3", "mp3")]
    public async Task The_filename_preview_follows_the_folder_and_preset(string preset, string extension)
    {
        await _shell.StartAndWaitAsync();
        await _vm.LoadAsync();
        var changed = 0;
        Downloads.PropertyChanged += (_, e) => changed += e.PropertyName == nameof(DownloadsSettingsViewModel.FilenamePreview) ? 1 : 0;

        General.DownloadFolder = @"D:\Videolar";
        Downloads.SelectedPreset = Downloads.Presets.Single(p => p.Id == preset);

        var today = DateTimeOffset.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal($@"D:\Videolar\Kanal adı\{today} - Video başlığı.{extension}", Downloads.FilenamePreview);
        Assert.True(changed >= 1);
    }

    [Fact]
    public async Task Advanced_copies_the_current_token_and_opens_the_folders()
    {
        await _shell.StartAndWaitAsync();
        await _vm.LoadAsync();

        Advanced.CopyTokenCommand.Execute(null);
        Assert.Equal(_shell.Store.Client!.Engine.Token, _shell.Prompts.Clipboard);
        Assert.Equal(_shell.Localization["Settings_TokenCopied"], Advanced.Status);

        Advanced.OpenDataFolderCommand.Execute(null);
        Advanced.OpenLogsCommand.Execute(null);
        Assert.Null(Advanced.Status);
        Assert.Equal([_shell.Paths.DataRoot, _shell.Paths.LogsDir], _shell.Shell.Opened);
        Assert.False(Advanced.CanExportDiagnostics);
    }

    [Fact]
    public async Task Advanced_reports_what_failed()
    {
        Advanced.CopyTokenCommand.Execute(null);
        Assert.Equal(_shell.Localization["Notice_EngineUnreachable"], Advanced.Status);

        await _shell.StartAndWaitAsync();
        _shell.Prompts.CopySucceeds = false;
        Advanced.CopyTokenCommand.Execute(null);
        Assert.Equal(_shell.Localization["Settings_CopyFailed"], Advanced.Status);

    }
}

/// <summary>Start with Windows, in memory.</summary>
public sealed class FakeAutostart : IAutostart
{
    private readonly List<bool> _sets = [];

    public bool Enabled { get; set; }

    public bool Fails { get; set; }

    /// <summary>Every change asked for, in order.</summary>
    public IReadOnlyList<bool> Sets => _sets;

    public bool IsEnabled => Enabled;

    public bool Set(bool enabled)
    {
        _sets.Add(enabled);
        if (Fails)
        {
            return false;
        }

        Enabled = enabled;
        return true;
    }
}
