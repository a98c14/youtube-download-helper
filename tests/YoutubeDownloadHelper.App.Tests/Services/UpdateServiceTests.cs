using System.Net.Http;
using Microsoft.Extensions.Time.Testing;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;

namespace YoutubeDownloadHelper.App.Tests.Services;

/// <summary>The app update flow (PLAN.md §9) behind <see cref="IAppUpdater"/>: no network, no Velopack.</summary>
public sealed class UpdateServiceTests : IAsyncDisposable
{
    private readonly ShellHarness _shell = new();
    private readonly FakeToastPresenter _toasts = new();
    private readonly AppEvents _events = new();
    private readonly AppEventLog _log;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeAppUpdater _updater = new();
    private readonly FakeEngineStop _engine;
    private readonly UpdateService _updates;

    public UpdateServiceTests()
    {
        _log = new AppEventLog(_events);
        _engine = new FakeEngineStop(_updater.Calls);
        var notifications = new NotificationService(_shell.Session, _shell.Localization, _toasts, _shell.Shell, _events);
        _updates = new UpdateService(_updater, _engine, _events, notifications, _time);
        _events.ExitRequested += (_, _) => _updater.Calls.Add("exit");
    }

    public async ValueTask DisposeAsync()
    {
        _updates.Dispose();
        await _shell.DisposeAsync();
    }

    [Fact]
    public void A_development_build_never_checks()
    {
        _updater.IsInstalled = false;
        using var updates = new UpdateService(_updater, _engine, new AppEvents(), timeProvider: _time);

        updates.Start();
        _time.Advance(UpdateService.CheckInterval * 2);

        Assert.Equal(UpdateState.Disabled, updates.State);
        Assert.False(updates.IsEnabled);
        Assert.Empty(_updater.Calls);
    }

    [Fact]
    public void It_checks_at_start_and_every_six_hours()
    {
        _updates.Start();
        Assert.Equal(["check"], _updater.Calls);
        Assert.Equal(UpdateState.UpToDate, _updates.State);
        Assert.Equal(_time.GetUtcNow(), _updates.LastChecked);

        _time.Advance(TimeSpan.FromHours(5));
        Assert.Single(_updater.Calls);

        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(["check", "check"], _updater.Calls);
    }

    [Fact]
    public async Task A_new_version_shows_one_toast_per_version()
    {
        _updater.Next = new AppUpdate("1.2.0");

        Assert.True(await _updates.CheckNowAsync(TestContext.Current.CancellationToken));
        Assert.True(await _updates.CheckNowAsync(TestContext.Current.CancellationToken));

        Assert.Equal(UpdateState.Available, _updates.State);
        Assert.Equal("1.2.0", _updates.AvailableVersion);
        Assert.True(_updates.CanInstall);
        var toast = Assert.Single(_toasts.Shown);
        Assert.Equal(ToastAction.Update, toast.Action);
        Assert.Contains("1.2.0", toast.Text, StringComparison.Ordinal);

        _updater.Next = new AppUpdate("1.3.0");
        await _updates.CheckNowAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, _toasts.Shown.Count);
    }

    [Fact]
    public async Task A_failed_check_keeps_an_update_found_before()
    {
        _updater.CheckError = new HttpRequestException("offline");
        Assert.False(await _updates.CheckNowAsync(TestContext.Current.CancellationToken));
        Assert.Equal(UpdateState.Failed, _updates.State);
        Assert.Equal(UpdateFailure.Check, _updates.Failure);

        _updater.CheckError = null;
        _updater.Next = new AppUpdate("1.2.0");
        await _updates.CheckNowAsync(TestContext.Current.CancellationToken);
        _updater.CheckError = new HttpRequestException("offline");
        Assert.True(await _updates.CheckNowAsync(TestContext.Current.CancellationToken));

        Assert.Equal(UpdateState.Available, _updates.State);
        Assert.True(_updates.CanInstall);
    }

    [Fact]
    public async Task Install_downloads_then_stops_the_engine_then_applies_and_exits()
    {
        _updater.Next = new AppUpdate("1.2.0");
        await _updates.CheckNowAsync(TestContext.Current.CancellationToken);
        _updater.Calls.Clear();

        Assert.True(await _updates.InstallAsync(TestContext.Current.CancellationToken));

        Assert.Equal(["download 1.2.0", "stop engine", "apply 1.2.0", "exit"], _updater.Calls);
        Assert.Equal(UpdateState.Applying, _updates.State);
        Assert.Equal(100, _updates.DownloadProgress);
        Assert.False(_engine.Resumed);
    }

    [Fact]
    public async Task An_engine_that_does_not_exit_in_time_does_not_stop_the_update()
    {
        _engine.Exits = false;
        _updater.Next = new AppUpdate("1.2.0");
        await _updates.CheckNowAsync(TestContext.Current.CancellationToken);

        Assert.True(await _updates.InstallAsync(TestContext.Current.CancellationToken));

        Assert.Contains("apply 1.2.0", _updater.Calls);
        Assert.Equal(1, _log.Exit);
    }

    [Fact]
    public async Task A_failed_download_leaves_the_engine_alone_and_can_be_retried()
    {
        _updater.Next = new AppUpdate("1.2.0");
        await _updates.CheckNowAsync(TestContext.Current.CancellationToken);
        _updater.DownloadError = new HttpRequestException("broken");

        Assert.False(await _updates.InstallAsync(TestContext.Current.CancellationToken));

        Assert.Equal(UpdateState.Failed, _updates.State);
        Assert.Equal(UpdateFailure.Download, _updates.Failure);
        Assert.DoesNotContain("stop engine", _updater.Calls);
        Assert.Equal(0, _log.Exit);
        Assert.True(_updates.CanInstall);

        _updater.DownloadError = null;
        Assert.True(await _updates.InstallAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, _log.Exit);
    }

    [Fact]
    public async Task A_failed_apply_starts_the_engine_again_and_keeps_the_app_running()
    {
        _updater.Next = new AppUpdate("1.2.0");
        await _updates.CheckNowAsync(TestContext.Current.CancellationToken);
        _updater.ApplyError = new InvalidOperationException("Update.exe missing");

        Assert.False(await _updates.InstallAsync(TestContext.Current.CancellationToken));

        Assert.True(_engine.Resumed);
        Assert.Equal(UpdateState.Failed, _updates.State);
        Assert.Equal(UpdateFailure.Apply, _updates.Failure);
        Assert.Equal(0, _log.Exit);
    }

    [Fact]
    public async Task A_click_on_the_update_toast_installs_it()
    {
        _updater.Next = new AppUpdate("1.2.0");
        await _updates.CheckNowAsync(TestContext.Current.CancellationToken);

        _toasts.Click(Assert.Single(_toasts.Shown));

        await Eventually.True(() => _log.Exit == 1);
        Assert.Contains("apply 1.2.0", _updater.Calls);
        Assert.Equal(1, _log.ShowWindow);
    }

    [Fact]
    public async Task Without_an_update_install_does_nothing()
    {
        await _updates.CheckNowAsync(TestContext.Current.CancellationToken);

        Assert.False(await _updates.InstallAsync(TestContext.Current.CancellationToken));
        _events.RequestUpdate();

        Assert.Equal(["check"], _updater.Calls);
        Assert.Equal(0, _log.Exit);
    }

    [Fact]
    public async Task The_main_window_banner_offers_restart_to_update()
    {
        var window = new MainWindowViewModel(
            _shell.Session, _shell.Localization, _shell.Languages, new NoDiagnosticsExporter(), _shell.Shell, _shell.Paths,
            _shell.Queue, _shell.Details, _shell.AddDialog, new NoSettingsWindow(), ShellHarness.SupervisorOptions, updates: _updates);
        Assert.False(window.ShowUpdateBanner);
        Assert.False(window.InstallUpdateCommand.CanExecute(null));

        _updater.Next = new AppUpdate("1.2.0");
        await _updates.CheckNowAsync(TestContext.Current.CancellationToken);

        Assert.True(window.ShowUpdateBanner);
        Assert.StartsWith("Yeni sürüm hazır: 1.2.0.", window.UpdateText, StringComparison.Ordinal);
        Assert.True(window.InstallUpdateCommand.CanExecute(null));

        _updater.DownloadError = new HttpRequestException("broken");
        await window.InstallUpdateCommand.ExecuteAsync(null);
        Assert.Equal("1.2.0 sürümüne güncellenemedi. Ayrıntılar günlükte.", window.UpdateText);

        _updater.DownloadError = null;
        await window.InstallUpdateCommand.ExecuteAsync(null);
        Assert.Equal("Güncelleme uygulanıyor, uygulama yeniden başlatılıyor…", window.UpdateText);
        Assert.False(window.InstallUpdateCommand.CanExecute(null));
        Assert.Equal(1, _log.Exit);
    }

    private sealed class FakeAppUpdater : IAppUpdater
    {
        public List<string> Calls { get; } = [];

        public bool IsInstalled { get; set; } = true;

        public string? CurrentVersion => IsInstalled ? "1.1.0" : null;

        public AppUpdate? Next { get; set; }

        public Exception? CheckError { get; set; }

        public Exception? DownloadError { get; set; }

        public Exception? ApplyError { get; set; }

        public Task<AppUpdate?> CheckAsync(CancellationToken cancellationToken)
        {
            Calls.Add("check");
            return CheckError is null ? Task.FromResult(Next) : Task.FromException<AppUpdate?>(CheckError);
        }

        public async Task DownloadAsync(AppUpdate update, Action<int> progress, CancellationToken cancellationToken)
        {
            Calls.Add("download " + update.Version);
            await Task.Yield();
            if (DownloadError is not null)
            {
                throw DownloadError;
            }

            progress(50);
            progress(100);
        }

        public void ApplyOnExit(AppUpdate update)
        {
            Calls.Add("apply " + update.Version);
            if (ApplyError is not null)
            {
                throw ApplyError;
            }
        }
    }

    private sealed class FakeEngineStop(List<string> calls) : IEngineUpdateStop
    {
        public bool Exits { get; set; } = true;

        public bool Resumed { get; private set; }

        public async Task<bool> StopForUpdateAsync(CancellationToken cancellationToken)
        {
            calls.Add("stop engine");
            await Task.Yield();
            return Exits;
        }

        public void ResumeAfterUpdate() => Resumed = true;
    }
}

/// <summary>The engine side of an update (PLAN.md §9): <c>POST /engine/shutdown</c>, wait for the exit, no restart.</summary>
public sealed class EngineUpdateStopTests : IAsyncDisposable
{
    private readonly ShellHarness _shell = new();

    public ValueTask DisposeAsync() => _shell.DisposeAsync();

    [Fact]
    public async Task The_engine_is_shut_down_even_when_it_keeps_downloading_after_Exit_and_no_other_is_started()
    {
        _shell.Engine.Settings = _shell.Engine.Settings with { KeepDownloadingAfterExit = true };
        await _shell.StartAndWaitAsync();

        Assert.True(await _shell.Session.StopForUpdateAsync(TestContext.Current.CancellationToken));

        Assert.Contains("POST /api/v1/engine/shutdown", _shell.Engine.Requests);
        Assert.False(_shell.Engine.IsRunning);
        Assert.Equal([Environment.ProcessId], _shell.WaitedForExit);
        Assert.Equal(SupervisorState.Stopped, _shell.Supervisor.Status.State);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(1, _shell.Engine.Starts);

        // The app's Exit that follows sends nothing more.
        var requests = _shell.Engine.Requests.Count;
        await _shell.Session.ExitAsync();
        Assert.Equal(requests, _shell.Engine.Requests.Count);
    }

    [Fact]
    public async Task After_a_failed_apply_the_engine_is_started_and_connected_again()
    {
        await _shell.StartAndWaitAsync();
        await _shell.Session.StopForUpdateAsync(TestContext.Current.CancellationToken);
        await _shell.Until(() => _shell.Session.Status != EngineConnectionStatus.Connected);

        _shell.Session.ResumeAfterUpdate();

        await _shell.Until(() => _shell.Session.Status == EngineConnectionStatus.Connected, "The engine was not started again.");
        Assert.Equal(2, _shell.Engine.Starts);
    }
}
