using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using YoutubeDownloadHelper.Client.Discovery;
using YoutubeDownloadHelper.Contracts.Discovery;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>Where the <see cref="EngineSupervisor"/> is.</summary>
public enum SupervisorState
{
    /// <summary>Nothing asked for an engine yet.</summary>
    Idle,

    /// <summary>Reading the discovery file and asking the engine it names (<c>GET /info</c>).</summary>
    Checking,

    /// <summary>No engine answered: one was started and the supervisor waits for it to be ready.</summary>
    Starting,

    /// <summary>An engine answered; the store connects to it.</summary>
    Ready,

    /// <summary>The engine could not be started; nothing more is tried until <see cref="EngineSupervisor.Retry"/>.</summary>
    Failed,

    /// <summary>The app is exiting; no engine is started any more.</summary>
    Stopped,
}

/// <summary>Why the supervisor gave up.</summary>
public enum EngineFailure
{
    None,

    /// <summary>The engine executable is missing or cannot be run.</summary>
    EngineMissing,

    /// <summary>The engine exited while starting (<see cref="SupervisorStatus.ExitCode"/>).</summary>
    EngineExited,

    /// <summary>No engine answered within <see cref="EngineSupervisorOptions.StartTimeout"/>.</summary>
    StartTimeout,

    /// <summary>A running engine speaks another API version.</summary>
    Incompatible,

    /// <summary>Every start attempt was used up by engines that stopped soon after the app connected to them.</summary>
    EngineLost,
}

/// <param name="State">Where the supervisor is.</param>
/// <param name="Attempt">The current or last start attempt since the last stable connection (0 when none).</param>
/// <param name="MaxAttempts">How many start attempts are made before it gives up.</param>
/// <param name="IsRestart">An engine was connected before: this start replaces one that was lost.</param>
/// <param name="Failure">Why it gave up, when <see cref="SupervisorState.Failed"/>.</param>
/// <param name="ExitCode">The engine's exit code, for <see cref="EngineFailure.EngineExited"/>.</param>
public sealed record SupervisorStatus(
    SupervisorState State,
    int Attempt,
    int MaxAttempts,
    bool IsRestart = false,
    EngineFailure Failure = EngineFailure.None,
    int? ExitCode = null);

public sealed class EngineSupervisorOptions
{
    /// <summary>How long a started engine has to answer (PLAN.md §7.4).</summary>
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Start attempts before the supervisor gives up (PLAN.md §7.4).</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>The wait before the second attempt; it doubles for each further one.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How often the discovery file is checked while an engine starts.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// A connection that lasted this long resets the attempt count, so an engine that crashes right after every start
    /// is not restarted forever.
    /// </summary>
    public TimeSpan StableConnection { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Finds the engine for the <see cref="Client.Store.EngineStore"/>, starting it when none answers (PLAN.md §7.4). The
/// store asks before every (re)connect: if the discovery file names an engine that answers <c>GET /info</c>, that is
/// the one; otherwise the supervisor starts <c>YoutubeDownloadHelper.Engine.exe</c> and waits up to 15 s for it. A
/// failed start is retried with backoff, up to 3 attempts, and then the supervisor gives up (the error panel) until
/// <see cref="Retry"/>. An engine that exits at once because another one already runs
/// (<see cref="EngineExitCodes.AlreadyRunning"/>) is not a failure: the other one may still be starting.
/// <para>
/// One check or start runs at a time; concurrent callers share it. <see cref="StatusChanged"/> is raised on the thread
/// that changed it, outside any lock.
/// </para>
/// </summary>
public sealed partial class EngineSupervisor : IEngineLocator, IDisposable
{
    private readonly IEngineProbe _probe;
    private readonly IEngineLauncher _launcher;
    private readonly EngineSupervisorOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private CancellationTokenSource _stop = new();
    private Task<EngineDiscovery?>? _pending;
    private SupervisorStatus _status;
    private int _attempts;
    private bool _everReady;
    private DateTimeOffset? _connectedSince;

    public EngineSupervisor(
        IEngineProbe probe,
        IEngineLauncher launcher,
        EngineSupervisorOptions? options = null,
        TimeProvider? timeProvider = null,
        ILogger<EngineSupervisor>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(launcher);
        _probe = probe;
        _launcher = launcher;
        _options = options ?? new EngineSupervisorOptions();
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _status = new SupervisorStatus(SupervisorState.Idle, 0, _options.MaxAttempts);
    }

    public event EventHandler<SupervisorStatus>? StatusChanged;

    public SupervisorStatus Status
    {
        get
        {
            lock (_lock)
            {
                return _status;
            }
        }
    }

    /// <summary>The engine to connect to, starting one if needed; null after giving up or stopping.</summary>
    public async ValueTask<EngineDiscovery?> LocateAsync(CancellationToken cancellationToken)
    {
        Task<EngineDiscovery?> task;
        lock (_lock)
        {
            if (_status.State is SupervisorState.Failed or SupervisorState.Stopped)
            {
                return null;
            }

            task = _pending ??= RunAsync();
        }

        return await task.WaitAsync(cancellationToken);
    }

    /// <summary>The store connected (its snapshot is in). After a stable connection, restarts are counted afresh.</summary>
    public void ReportConnected()
    {
        lock (_lock)
        {
            _connectedSince ??= _time.GetUtcNow();
        }
    }

    /// <summary>After giving up: tries again from the first attempt, at once.</summary>
    public void Retry()
    {
        SupervisorStatus status;
        lock (_lock)
        {
            if (_status.State != SupervisorState.Failed)
            {
                return;
            }

            _attempts = 0;
            status = _status = new SupervisorStatus(SupervisorState.Idle, 0, _options.MaxAttempts, _everReady);
            _pending ??= RunAsync();
        }

        StatusChanged?.Invoke(this, status);
    }

    /// <summary>The app is exiting: stops a start in progress, and starts no engine any more.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (_status.State == SupervisorState.Stopped)
            {
                return;
            }
        }

        SetStatus(s => s with { State = SupervisorState.Stopped });
        _stop.Cancel();
    }

    /// <summary>
    /// After <see cref="Stop"/> for an app update that could not be applied: engines are started again, from the first
    /// attempt.
    /// </summary>
    public void Resume()
    {
        SupervisorStatus status;
        CancellationTokenSource stopped;
        lock (_lock)
        {
            if (_status.State != SupervisorState.Stopped)
            {
                return;
            }

            stopped = _stop;
            _stop = new CancellationTokenSource();
            _attempts = 0;
            status = _status = new SupervisorStatus(SupervisorState.Idle, 0, _options.MaxAttempts, _everReady);
        }

        stopped.Dispose();
        StatusChanged?.Invoke(this, status);
    }

    public void Dispose()
    {
        Stop();
        _stop.Dispose();
    }

    private async Task<EngineDiscovery?> RunAsync()
    {
        // Never complete inside the caller's lock: _pending must be set before it is cleared.
        await Task.Yield();
        CancellationToken stop;
        lock (_lock)
        {
            stop = _stop.Token;
        }

        try
        {
            return await EnsureEngineAsync(stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            // A bug or an unexpected I/O error must not kill the store's loop: report no engine, try again later.
            LogUnexpected(_logger, ex);
            SetStatus(s => s with { State = SupervisorState.Idle });
            return null;
        }
        finally
        {
            lock (_lock)
            {
                _pending = null;
            }
        }
    }

    private async Task<EngineDiscovery?> EnsureEngineAsync(CancellationToken cancellationToken)
    {
        SetStatus(s => s with { State = SupervisorState.Checking });
        var check = await _probe.CheckAsync(cancellationToken);
        if (check is { IsReady: true, Discovery: { } running })
        {
            return Ready(running, check);
        }

        if (check.Status == DiscoveryStatus.Incompatible)
        {
            return Fail(EngineFailure.Incompatible, null, check);
        }

        LogNotRunning(_logger, check.Status);
        lock (_lock)
        {
            if (_connectedSince is { } since && _time.GetUtcNow() - since >= _options.StableConnection)
            {
                _attempts = 0;
            }

            _connectedSince = null;
        }

        // Only when no attempt is left at all: the engines started before were lost soon after connecting.
        var failure = EngineFailure.EngineLost;
        int? exitCode = null;
        while (true)
        {
            int attempt;
            lock (_lock)
            {
                if (_attempts >= _options.MaxAttempts)
                {
                    break;
                }

                attempt = ++_attempts;
            }

            if (attempt > 1)
            {
                await Task.Delay(_options.RetryDelay * Math.Pow(2, attempt - 2), _time, cancellationToken);
            }

            SetStatus(s => s with { State = SupervisorState.Starting, Attempt = attempt, IsRestart = _everReady });
            var outcome = await StartOnceAsync(attempt, cancellationToken);
            if (outcome.Engine is { } started)
            {
                return Ready(started, outcome.Check);
            }

            (failure, exitCode) = (outcome.Failure, outcome.ExitCode);
            if (failure is EngineFailure.EngineMissing or EngineFailure.Incompatible)
            {
                break;
            }
        }

        return Fail(failure, exitCode, null);
    }

    private async Task<StartOutcome> StartOnceAsync(int attempt, CancellationToken cancellationToken)
    {
        IEngineProcess process;
        try
        {
            process = _launcher.Launch();
        }
        catch (EngineLaunchException ex)
        {
            LogLaunchFailed(_logger, _launcher.EnginePath, ex);
            return new StartOutcome(EngineFailure.EngineMissing);
        }

        using (process)
        {
            LogLaunched(_logger, process.Id, attempt, _options.MaxAttempts);
            var deadline = _time.GetUtcNow() + _options.StartTimeout;
            while (true)
            {
                await Task.Delay(_options.PollInterval, _time, cancellationToken);
                var check = await _probe.CheckAsync(cancellationToken);
                if (check is { IsReady: true, Discovery: { } engine })
                {
                    return new StartOutcome(EngineFailure.None, Engine: engine, Check: check);
                }

                if (check.Status == DiscoveryStatus.Incompatible)
                {
                    return new StartOutcome(EngineFailure.Incompatible);
                }

                // AlreadyRunning: another engine holds the single-instance mutex. It may still be starting; wait for it.
                if (process.HasExited && process.ExitCode is { } code && code != EngineExitCodes.AlreadyRunning)
                {
                    LogExited(_logger, process.Id, code);
                    return new StartOutcome(EngineFailure.EngineExited, code);
                }

                if (_time.GetUtcNow() >= deadline)
                {
                    LogTimedOut(_logger, process.Id, _options.StartTimeout.TotalSeconds, check.Status);
                    return new StartOutcome(EngineFailure.StartTimeout);
                }
            }
        }
    }

    private EngineDiscovery Ready(EngineDiscovery engine, DiscoveryCheck? check)
    {
        lock (_lock)
        {
            _everReady = true;
        }

        // Never log the discovery record itself: it holds the token.
        LogReady(_logger, engine.Pid, engine.EngineVersion, engine.BaseUrl, check?.Info?.ApiVersion ?? engine.ApiVersion);
        SetStatus(s => s with { State = SupervisorState.Ready, Failure = EngineFailure.None, ExitCode = null });
        return engine;
    }

    private EngineDiscovery? Fail(EngineFailure failure, int? exitCode, DiscoveryCheck? check)
    {
        LogGaveUp(_logger, failure, exitCode, check?.Discovery?.ApiVersion);
        SetStatus(s => s.State == SupervisorState.Stopped ? s : s with { State = SupervisorState.Failed, Failure = failure, ExitCode = exitCode });
        return null;
    }

    private void SetStatus(Func<SupervisorStatus, SupervisorStatus> change)
    {
        SupervisorStatus status;
        lock (_lock)
        {
            if (_status.State == SupervisorState.Stopped)
            {
                return;
            }

            var next = change(_status);
            if (next == _status)
            {
                return;
            }

            status = _status = next;
        }

        StatusChanged?.Invoke(this, status);
    }

    private sealed record StartOutcome(EngineFailure Failure, int? ExitCode = null, EngineDiscovery? Engine = null, DiscoveryCheck? Check = null);

    [LoggerMessage(Level = LogLevel.Information, Message = "No engine answers ({Status}); starting one")]
    private static partial void LogNotRunning(ILogger logger, DiscoveryStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Started engine process {Pid} (attempt {Attempt} of {MaxAttempts})")]
    private static partial void LogLaunched(ILogger logger, int pid, int attempt, int maxAttempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "The engine {EnginePath} could not be started")]
    private static partial void LogLaunchFailed(ILogger logger, string enginePath, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Engine process {Pid} exited with code {ExitCode} while starting")]
    private static partial void LogExited(ILogger logger, int pid, int exitCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Engine process {Pid} did not answer within {Seconds} s (last check: {Status})")]
    private static partial void LogTimedOut(ILogger logger, int pid, double seconds, DiscoveryStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Engine {Pid} (version {EngineVersion}, API {ApiVersion}) is ready at {BaseUrl}")]
    private static partial void LogReady(ILogger logger, int pid, string engineVersion, string baseUrl, int apiVersion);

    [LoggerMessage(Level = LogLevel.Error, Message = "Gave up starting the engine: {Failure} (exit code {ExitCode}, API version {ApiVersion})")]
    private static partial void LogGaveUp(ILogger logger, EngineFailure failure, int? exitCode, int? apiVersion);

    [LoggerMessage(Level = LogLevel.Error, Message = "The engine supervisor failed")]
    private static partial void LogUnexpected(ILogger logger, Exception exception);
}
