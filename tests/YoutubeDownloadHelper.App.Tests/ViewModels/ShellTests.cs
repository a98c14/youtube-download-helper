using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.Contracts.Discovery;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>The main window's shell against a fake engine (PLAN.md §7.4): start, connection loss, giving up, exit.</summary>
public sealed class ShellTests : IAsyncDisposable
{
    private readonly ShellHarness _shell = new();
    private readonly List<EngineConnectionStatus> _statuses = [];

    public ShellTests() =>
        _shell.ViewModel.PropertyChanged += (_, _) =>
        {
            lock (_statuses)
            {
                if (_statuses.Count == 0 || _statuses[^1] != _shell.ViewModel.Status)
                {
                    _statuses.Add(_shell.ViewModel.Status);
                }
            }
        };

    private IReadOnlyList<EngineConnectionStatus> Statuses
    {
        get
        {
            lock (_statuses)
            {
                return [.. _statuses];
            }
        }
    }

    public ValueTask DisposeAsync() => _shell.DisposeAsync();

    [Fact]
    public async Task Starts_the_engine_and_shows_the_connection_and_the_yt_dlp_version()
    {
        var vm = _shell.ViewModel;
        Assert.True(vm.IsStarting);
        Assert.Equal("Motor başlatılıyor…", vm.ConnectionText);
        Assert.Equal(string.Empty, vm.YtDlpText);

        await _shell.StartAndWaitAsync();

        Assert.Equal(1, _shell.Engine.Starts);
        Assert.Single(_shell.Launcher.Launches);
        Assert.Equal("Motor bağlı", vm.ConnectionText);
        await Eventually.True(() => vm.YtDlpText == "yt-dlp 2026.11.01");
        Assert.False(vm.ShowReconnectBanner);
        Assert.False(vm.ShowErrorPanel);
    }

    [Fact]
    public async Task A_running_engine_is_used()
    {
        _shell.Engine.Start();

        await _shell.StartAndWaitAsync();

        Assert.Empty(_shell.Launcher.Launches);
        Assert.Equal(1, _shell.Engine.Starts);
    }

    [Fact]
    public async Task A_lost_engine_shows_Reconnecting_and_is_restarted()
    {
        await _shell.StartAndWaitAsync();
        using var gate = new ManualResetEventSlim();
        _shell.Launcher.OnLaunch = _ =>
        {
            gate.Wait(TestContext.Current.CancellationToken);
            _shell.Engine.Start();
        };

        _shell.Engine.Kill();

        await Eventually.True(() => _shell.ViewModel.ShowReconnectBanner);
        await Eventually.True(() => _shell.ViewModel.ReconnectText == "Motor yeniden başlatılıyor (deneme 1/3)…");
        Assert.Equal("Yeniden bağlanılıyor…", _shell.ViewModel.ConnectionText);
        gate.Set();
        await Eventually.True(() => _shell.ViewModel.IsConnected);
        Assert.Equal(2, _shell.Engine.Starts);
        Assert.Equal(
            [EngineConnectionStatus.Connected, EngineConnectionStatus.Reconnecting, EngineConnectionStatus.Connected],
            Statuses.SkipWhile(s => s == EngineConnectionStatus.Starting));
    }

    [Fact]
    public async Task An_engine_that_cannot_start_shows_the_error_panel_until_Try_again_works()
    {
        _shell.Launcher.OnLaunch = p => p.Exit(EngineExitCodes.Failed);
        var vm = _shell.ViewModel;

        _shell.Session.Start();

        await Eventually.True(() => vm.ShowErrorPanel);
        Assert.Equal(3, _shell.Launcher.Launches.Count);
        Assert.Equal("Motor çalışmıyor", vm.ConnectionText);
        Assert.Equal("Motor başlarken kapandı (çıkış kodu 1). Ayrıntılar günlük dosyalarında.", vm.ErrorText);

        // Export diagnostics arrives with #63.
        Assert.False(vm.CanExportDiagnostics);
        Assert.False(vm.ExportDiagnosticsCommand.CanExecute(null));

        vm.OpenLogsCommand.Execute(null);
        Assert.Equal([_shell.Paths.LogsDir], _shell.Shell.Opened);

        _shell.Launcher.OnLaunch = _ => _shell.Engine.Start();
        vm.RetryCommand.Execute(null);
        await Eventually.True(() => vm.IsConnected);
        Assert.False(vm.ShowErrorPanel);
    }

    [Fact]
    public async Task A_missing_engine_says_so()
    {
        _shell.Launcher.Missing = true;

        _shell.Session.Start();

        await Eventually.True(() => _shell.ViewModel.ShowErrorPanel);
        Assert.Equal(
            "YoutubeDownloadHelper.Engine.exe bulunamadı. Uygulamayı yeniden yüklemeyi deneyin.",
            _shell.ViewModel.ErrorText);
    }

    [Fact]
    public async Task Exit_shuts_the_engine_down_and_starts_no_other()
    {
        await _shell.StartAndWaitAsync();

        await _shell.Session.ExitAsync();

        Assert.Contains("POST /api/v1/engine/shutdown", _shell.Engine.Requests);
        Assert.False(_shell.Engine.IsRunning);
        Assert.Equal(SupervisorState.Stopped, _shell.Supervisor.Status.State);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(1, _shell.Engine.Starts);
    }

    [Fact]
    public async Task Exit_leaves_the_engine_running_when_it_keeps_downloading_after_Exit()
    {
        _shell.Engine.Settings = _shell.Engine.Settings with { KeepDownloadingAfterExit = true };
        await _shell.StartAndWaitAsync();

        await _shell.Session.ExitAsync();

        Assert.DoesNotContain("POST /api/v1/engine/shutdown", _shell.Engine.Requests);
        Assert.True(_shell.Engine.IsRunning);
    }

    [Fact]
    public async Task Switching_language_updates_the_texts_and_is_stored_in_the_engine()
    {
        await _shell.StartAndWaitAsync();
        var vm = _shell.ViewModel;
        var refreshed = 0;
        vm.PropertyChanged += (_, e) => refreshed += string.IsNullOrEmpty(e.PropertyName) ? 1 : 0;

        vm.SelectedLanguage = vm.Languages.Single(l => l.Code == UiLanguages.English);

        Assert.Equal("Engine connected", vm.ConnectionText);
        Assert.Equal(UiLanguages.English, vm.SelectedLanguage.Code);
        Assert.True(refreshed > 0);
        await Eventually.True(() => _shell.Engine.Settings.UiLanguage == UiLanguages.English);
        Assert.Equal(UiLanguages.English, _shell.Preferences.Load().UiLanguage);
    }

    [Fact]
    public async Task The_engines_language_applies_once_connected()
    {
        _shell.Engine.Settings = _shell.Engine.Settings with { UiLanguage = UiLanguages.English };

        await _shell.StartAndWaitAsync();

        await Eventually.True(() => _shell.Localization.Language == UiLanguages.English);
        Assert.Equal("Engine connected", _shell.ViewModel.ConnectionText);

        // Saved right after the switch.
        await Eventually.True(() => _shell.Preferences.Load().UiLanguage == UiLanguages.English);
    }

    [Fact]
    public async Task A_switch_before_the_engine_answers_is_sent_once_it_does()
    {
        await _shell.Languages.SwitchAsync(UiLanguages.English);

        await _shell.StartAndWaitAsync();

        await Eventually.True(() => _shell.Engine.Settings.UiLanguage == UiLanguages.English);
        await _shell.Languages.LastSync;
        Assert.Equal(UiLanguages.English, _shell.Localization.Language);
    }

    [Fact]
    public async Task The_last_language_shows_before_the_engine_answers()
    {
        new AppPreferencesStore(_shell.Paths.PreferencesFile).Save(new AppPreferences(UiLanguages.English));

        await using var next = new ShellHarness(_shell.DataRoot);

        Assert.Equal(UiLanguages.English, next.Localization.Language);
        Assert.Equal("Starting the engine…", next.ViewModel.ConnectionText);
    }
}
