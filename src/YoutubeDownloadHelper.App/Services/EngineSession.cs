using System.ComponentModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Client.Store;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>What the UI shows about the engine connection (PLAN.md §7.4).</summary>
public enum EngineConnectionStatus
{
    /// <summary>No engine connected yet: it is being found or started.</summary>
    Starting,

    Connected,

    /// <summary>The connection was lost: the "Reconnecting…" banner, while the engine is reconnected or restarted.</summary>
    Reconnecting,

    /// <summary>The supervisor gave up: the error panel.</summary>
    Failed,
}

/// <summary>
/// The app's connection to the engine: the <see cref="EngineStore"/> the view models bind to, with the
/// <see cref="EngineSupervisor"/> as its locator, and the exit sequence. Every change is raised on the store's
/// synchronization context (the UI thread in the app).
/// </summary>
public sealed partial class EngineSession : ObservableObject, IAsyncDisposable, IEngineUpdateStop
{
    private static readonly TimeSpan ExitRequestTimeout = TimeSpan.FromSeconds(3);

    private readonly SynchronizationContext? _context;
    private readonly ILogger _logger;
    private readonly Func<int, TimeSpan, CancellationToken, Task<bool>> _waitForExit;
    private bool _everConnected;
    private bool _exited;
    private bool _stoppedForUpdate;

    /// <param name="supervisor">Starts the engine when none runs.</param>
    /// <param name="store">The connection.</param>
    /// <param name="context">The UI context.</param>
    /// <param name="logger">The app log.</param>
    /// <param name="waitForExit">
    /// Waits for a process (PID, timeout) to exit, true when it did; tests replace it. Default: <see cref="ProcessExit.WaitAsync"/>.
    /// </param>
    public EngineSession(
        EngineSupervisor supervisor,
        EngineStore store,
        SynchronizationContext? context = null,
        ILogger<EngineSession>? logger = null,
        Func<int, TimeSpan, CancellationToken, Task<bool>>? waitForExit = null)
    {
        ArgumentNullException.ThrowIfNull(supervisor);
        ArgumentNullException.ThrowIfNull(store);
        Supervisor = supervisor;
        Store = store;
        _context = context;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _waitForExit = waitForExit ?? ProcessExit.WaitAsync;
        SupervisorStatus = supervisor.Status;
        store.PropertyChanged += OnStorePropertyChanged;
        supervisor.StatusChanged += OnSupervisorStatusChanged;
    }

    /// <summary>The store connected (or reconnected) and has fresh data. Raised on the store's context.</summary>
    public event EventHandler<EngineClient>? Connected;

    public EngineSupervisor Supervisor { get; }

    public EngineStore Store { get; }

    public EngineConnectionStatus Status { get; private set; } = EngineConnectionStatus.Starting;

    public SupervisorStatus SupervisorStatus { get; private set; }

    /// <summary>Starts connecting (and the engine, when none runs).</summary>
    public void Start() => Store.Start();

    /// <summary>
    /// The app's Exit (PLAN.md §7.4): no engine is started any more, then <c>POST /engine/shutdown</c> unless "keep
    /// downloading after Exit" is on, and the store disconnects. Never throws for an engine that is gone.
    /// </summary>
    public async Task ExitAsync()
    {
        if (_exited)
        {
            return;
        }

        _exited = true;
        Supervisor.Stop();
        if (!_stoppedForUpdate && Store.Client is { } client)
        {
            var keepRunning = false;
            try
            {
                using var timeout = new CancellationTokenSource(ExitRequestTimeout);
                keepRunning = (await client.GetSettingsAsync(timeout.Token)).KeepDownloadingAfterExit;
            }
            catch (Exception ex) when (ex is HttpRequestException or EngineApiException or OperationCanceledException or System.Text.Json.JsonException)
            {
                LogExitRequestFailed(_logger, "GET /settings", ex);
            }

            if (keepRunning)
            {
                LogKeepRunning(_logger);
            }
            else
            {
                try
                {
                    using var timeout = new CancellationTokenSource(ExitRequestTimeout);
                    await client.ShutdownAsync(timeout.Token);
                    LogShutdownRequested(_logger);
                }
                catch (Exception ex) when (ex is HttpRequestException or EngineApiException or OperationCanceledException)
                {
                    LogExitRequestFailed(_logger, "POST /engine/shutdown", ex);
                }
            }
        }

        await Store.DisposeAsync();
    }

    /// <summary>How long an update waits for the engine to exit (it finishes its shutdown first).</summary>
    public static TimeSpan UpdateStopTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public async Task<bool> StopForUpdateAsync(CancellationToken cancellationToken)
    {
        Supervisor.Stop();
        _stoppedForUpdate = true;
        if (Store.Client is not { } client)
        {
            LogUpdateNoEngine(_logger);
            return true;
        }

        var pid = client.Engine.Pid;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ExitRequestTimeout);
            await client.ShutdownAsync(timeout.Token);
            LogUpdateShutdownRequested(_logger, pid);
        }
        catch (Exception ex) when (ex is HttpRequestException or EngineApiException or OperationCanceledException)
        {
            LogExitRequestFailed(_logger, "POST /engine/shutdown", ex);
        }

        try
        {
            return await _waitForExit(pid, UpdateStopTimeout, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void ResumeAfterUpdate()
    {
        _stoppedForUpdate = false;
        Supervisor.Resume();
    }

    public async ValueTask DisposeAsync()
    {
        Store.PropertyChanged -= OnStorePropertyChanged;
        Supervisor.StatusChanged -= OnSupervisorStatusChanged;
        await Store.DisposeAsync();
        Supervisor.Dispose();
    }

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(EngineStore.State))
        {
            return;
        }

        if (Store.State == ConnectionState.Connected)
        {
            _everConnected = true;
            Supervisor.ReportConnected();
            Update();
            if (Store.Client is { } client)
            {
                Connected?.Invoke(this, client);
            }
        }
        else
        {
            Update();
        }
    }

    private void OnSupervisorStatusChanged(object? sender, SupervisorStatus status)
    {
        // Raised on the supervisor's threads: move to the store's context, without waiting (the supervisor may hold
        // up the store's loop).
        if (_context is null)
        {
            lock (Store.SyncRoot)
            {
                ApplySupervisorStatus();
            }
        }
        else
        {
            _context.Post(_ => ApplySupervisorStatus(), null);
        }
    }

    private void ApplySupervisorStatus()
    {
        var status = Supervisor.Status;
        if (status != SupervisorStatus)
        {
            SupervisorStatus = status;
            OnPropertyChanged(nameof(SupervisorStatus));
        }

        Update();
    }

    private void Update()
    {
        var status = Store.State == ConnectionState.Connected ? EngineConnectionStatus.Connected
            : SupervisorStatus.State == SupervisorState.Failed ? EngineConnectionStatus.Failed
            : _everConnected ? EngineConnectionStatus.Reconnecting
            : EngineConnectionStatus.Starting;
        if (status != Status)
        {
            Status = status;
            OnPropertyChanged(nameof(Status));
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Exit: asked the engine to shut down")]
    private static partial void LogShutdownRequested(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Update: asked engine {Pid} to shut down")]
    private static partial void LogUpdateShutdownRequested(ILogger logger, int pid);

    [LoggerMessage(Level = LogLevel.Information, Message = "Update: no engine connected to stop")]
    private static partial void LogUpdateNoEngine(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Exit: the engine keeps running (keep downloading after Exit)")]
    private static partial void LogKeepRunning(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Exit: {Request} failed")]
    private static partial void LogExitRequestFailed(ILogger logger, string request, Exception exception);
}
