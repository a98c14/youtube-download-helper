using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>Where the app update stands (<see cref="UpdateService.State"/>).</summary>
public enum UpdateState
{
    /// <summary>Not a Velopack install (a development build): no checks.</summary>
    Disabled,

    /// <summary>Not checked yet.</summary>
    Idle,

    Checking,

    UpToDate,

    /// <summary>A newer version can be installed ("Restart to update").</summary>
    Available,

    Downloading,

    /// <summary>The engine is being stopped, then the app exits and Velopack applies the update.</summary>
    Applying,

    /// <summary>The last check or install failed (<see cref="UpdateService.Failure"/>).</summary>
    Failed,
}

/// <summary>What failed last (<see cref="UpdateState.Failed"/>).</summary>
public enum UpdateFailure
{
    None,
    Check,
    Download,
    Apply,
}

/// <summary>The engine side of an update: stop it before Velopack replaces its files (PLAN.md §9).</summary>
public interface IEngineUpdateStop
{
    /// <summary>
    /// Starts no engine any more, asks the running one to shut down (whatever "keep downloading after Exit" says) and
    /// waits for its process to exit. False when it did not exit in time (Velopack then kills it). Never throws.
    /// </summary>
    Task<bool> StopForUpdateAsync(CancellationToken cancellationToken);

    /// <summary>The update could not be applied: engines are started (and connected to) again.</summary>
    void ResumeAfterUpdate();
}

/// <summary>
/// The app update flow (PLAN.md §9): checks at <see cref="Start"/> and every <see cref="CheckInterval"/>, announces a
/// new version with a toast (once per version) and the main window's banner, and on accept (the banner's button, a
/// click on the toast, <see cref="AppEvents.UpdateRequested"/>) downloads it, stops the engine, has Velopack apply it
/// once the app has exited, and exits the app. The Settings → Updates page (#63) binds to it and calls
/// <see cref="CheckNowAsync"/>. Changes are raised on the UI context when one is given.
/// </summary>
public sealed partial class UpdateService : ObservableObject, IDisposable
{
    /// <summary>How often to check while the app runs.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private readonly IAppUpdater _updater;
    private readonly IEngineUpdateStop _engine;
    private readonly NotificationService? _notifications;
    private readonly AppEvents _events;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SynchronizationContext? _uiContext;
    private AppUpdate? _update;
    private string? _announced;
    private ITimer? _timer;
    private UpdateState _state;
    private UpdateFailure _failure;
    private string? _availableVersion;
    private int _downloadProgress;
    private DateTimeOffset? _lastChecked;

    public UpdateService(
        IAppUpdater updater,
        IEngineUpdateStop engine,
        AppEvents events,
        NotificationService? notifications = null,
        TimeProvider? timeProvider = null,
        ILogger<UpdateService>? logger = null,
        SynchronizationContext? uiContext = null)
    {
        ArgumentNullException.ThrowIfNull(updater);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(events);
        _updater = updater;
        _engine = engine;
        _events = events;
        _notifications = notifications;
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _uiContext = uiContext;
        State = updater.IsInstalled ? UpdateState.Idle : UpdateState.Disabled;
        events.UpdateRequested += (_, _) => _ = InstallAsync();
    }

    /// <summary>The running app's version; null for a development build.</summary>
    public string? CurrentVersion => _updater.CurrentVersion;

    public bool IsEnabled => State != UpdateState.Disabled;

    public UpdateState State
    {
        get => _state;
        private set => SetProperty(ref _state, value);
    }

    public UpdateFailure Failure
    {
        get => _failure;
        private set => SetProperty(ref _failure, value);
    }

    /// <summary>The newer version found by the last check; null when none.</summary>
    public string? AvailableVersion
    {
        get => _availableVersion;
        private set => SetProperty(ref _availableVersion, value);
    }

    /// <summary>While <see cref="UpdateState.Downloading"/>: 0–100.</summary>
    public int DownloadProgress
    {
        get => _downloadProgress;
        private set => SetProperty(ref _downloadProgress, value);
    }

    /// <summary>When the last check completed.</summary>
    public DateTimeOffset? LastChecked
    {
        get => _lastChecked;
        private set => SetProperty(ref _lastChecked, value);
    }

    /// <summary>An update can be installed now.</summary>
    public bool CanInstall => _update is not null && State is UpdateState.Available or UpdateState.Failed;

    /// <summary>Checks now and every <see cref="CheckInterval"/>; nothing for a development build.</summary>
    public void Start()
    {
        if (!IsEnabled || _timer is not null)
        {
            return;
        }

        _timer = _time.CreateTimer(_ => OnUiContext(() => _ = CheckNowAsync()), null, CheckInterval, CheckInterval);
        _ = CheckNowAsync();
    }

    /// <summary>
    /// Checks for a newer version (the timer, Settings → Updates' Check now). True when one is available. Skipped
    /// while a check or an install runs.
    /// </summary>
    public async Task<bool> CheckNowAsync(CancellationToken cancellationToken = default)
    {
        if (!IsEnabled || State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Applying)
        {
            return AvailableVersion is not null;
        }

        State = UpdateState.Checking;
        AppUpdate? update;
        try
        {
            update = await _updater.CheckAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            LogCheckFailed(_logger, ex);
            if (_update is null)
            {
                Fail(UpdateFailure.Check);
            }
            else
            {
                // The update found before can still be installed.
                State = UpdateState.Available;
            }

            return _update is not null;
        }

        LastChecked = _time.GetUtcNow();
        _update = update;
        AvailableVersion = update?.Version;
        Failure = UpdateFailure.None;
        State = update is null ? UpdateState.UpToDate : UpdateState.Available;
        OnPropertyChanged(nameof(CanInstall));
        if (update is null)
        {
            return false;
        }

        if (!string.Equals(_announced, update.Version, StringComparison.Ordinal))
        {
            _announced = update.Version;
            LogAvailable(_logger, CurrentVersion, update.Version);
            _notifications?.NotifyUpdateAvailable(update.Version);
        }

        return true;
    }

    /// <summary>
    /// "Restart to update": downloads the update, stops the engine and exits the app, and Velopack applies the update
    /// and starts the new version. False (and <see cref="UpdateState.Failed"/>) when it could not; nothing happens
    /// without an available update.
    /// </summary>
    public async Task<bool> InstallAsync(CancellationToken cancellationToken = default)
    {
        if (!CanInstall || _update is not { } update)
        {
            return false;
        }

        State = UpdateState.Downloading;
        DownloadProgress = 0;
        OnPropertyChanged(nameof(CanInstall));
        try
        {
            await _updater.DownloadAsync(update, p => OnUiContext(() => DownloadProgress = Math.Clamp(p, 0, 100)), cancellationToken);
        }
        catch (Exception ex)
        {
            LogDownloadFailed(_logger, update.Version, ex);
            Fail(UpdateFailure.Download);
            return false;
        }

        State = UpdateState.Applying;
        LogApplying(_logger, update.Version);
        if (!await _engine.StopForUpdateAsync(cancellationToken))
        {
            LogEngineStillRunning(_logger);
        }

        try
        {
            _updater.ApplyOnExit(update);
        }
        catch (Exception ex)
        {
            LogApplyFailed(_logger, update.Version, ex);
            _engine.ResumeAfterUpdate();
            Fail(UpdateFailure.Apply);
            return false;
        }

        _events.RequestExit();
        return true;
    }

    public void Dispose() => _timer?.Dispose();

    private void Fail(UpdateFailure failure)
    {
        Failure = failure;
        State = UpdateState.Failed;
        OnPropertyChanged(nameof(CanInstall));
    }

    private void OnUiContext(Action action)
    {
        if (_uiContext is null)
        {
            action();
        }
        else
        {
            _uiContext.Post(_ => action(), null);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "App update available: {Current} -> {Version}")]
    private static partial void LogAvailable(ILogger logger, string? current, string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checking for an app update failed")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Downloading app update {Version} failed")]
    private static partial void LogDownloadFailed(ILogger logger, string version, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying app update {Version}: stopping the engine, then exiting")]
    private static partial void LogApplying(ILogger logger, string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The engine did not exit before the update; Velopack will stop it")]
    private static partial void LogEngineStillRunning(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Applying app update {Version} failed; the engine is started again")]
    private static partial void LogApplyFailed(ILogger logger, string version, Exception exception);
}
