using Microsoft.Extensions.Time.Testing;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.Client.Discovery;
using YoutubeDownloadHelper.Contracts.Discovery;

namespace YoutubeDownloadHelper.App.Tests.Services;

public sealed class EngineSupervisorTests : IDisposable
{
    private readonly FakeTimeProvider _time = new();
    private readonly FakeProbe _probe = new();
    private readonly FakeLauncher _launcher;
    private readonly List<SupervisorStatus> _statuses = [];
    private readonly EngineSupervisor _supervisor;

    // Kept here: FakeTimeProvider's timers, like real ones, stop when they are collected, and an unrooted one was.
    private readonly List<ITimer> _timers = [];

    public EngineSupervisorTests()
    {
        _launcher = new FakeLauncher(_time);
        _supervisor = new EngineSupervisor(_probe, _launcher, new EngineSupervisorOptions(), _time);
        _supervisor.StatusChanged += (_, status) =>
        {
            lock (_statuses)
            {
                _statuses.Add(status);
            }
        };
    }

    private IReadOnlyList<SupervisorStatus> Statuses
    {
        get
        {
            lock (_statuses)
            {
                return [.. _statuses];
            }
        }
    }

    public void Dispose()
    {
        _supervisor.Dispose();
        foreach (var timer in _timers)
        {
            timer.Dispose();
        }
    }

    [Fact]
    public async Task A_running_engine_is_used_without_starting_one()
    {
        _probe.Answer(FakeProbe.Ready(77));

        var engine = await LocateAsync();

        Assert.Equal(77, engine?.Pid);
        Assert.Empty(_launcher.Launches);
        Assert.Equal(SupervisorState.Ready, _supervisor.Status.State);
        Assert.Equal(0, _supervisor.Status.Attempt);
    }

    [Fact]
    public async Task No_engine_starts_one_and_waits_until_it_is_ready()
    {
        var started = _time.GetUtcNow();
        _launcher.OnLaunch = p => ReadyAfter(TimeSpan.FromSeconds(3), p.Id);

        var engine = await LocateAsync();

        Assert.Equal(1001, engine?.Pid);
        Assert.Single(_launcher.Launches);
        Assert.InRange(_time.GetUtcNow() - started, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4));
        Assert.Equal(
            [SupervisorState.Checking, SupervisorState.Starting, SupervisorState.Ready],
            Statuses.Select(s => s.State));
        Assert.Equal(new SupervisorStatus(SupervisorState.Ready, 1, 3), _supervisor.Status);
    }

    [Fact]
    public async Task An_engine_that_exits_is_retried_with_backoff_then_the_supervisor_gives_up()
    {
        _launcher.OnLaunch = p => p.Exit(EngineExitCodes.Failed);

        Assert.Null(await LocateAsync());

        var launches = _launcher.Launches;
        Assert.Equal(3, launches.Count);
        Assert.InRange(launches[1] - launches[0], TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3));
        Assert.InRange(launches[2] - launches[1], TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(5));
        Assert.Equal(
            new SupervisorStatus(SupervisorState.Failed, 3, 3, Failure: EngineFailure.EngineExited, ExitCode: EngineExitCodes.Failed),
            _supervisor.Status);
        Assert.Equal([1, 2, 3], Statuses.Where(s => s.State == SupervisorState.Starting).Select(s => s.Attempt));

        // Given up: nothing more is tried until Retry.
        Assert.Null(await _supervisor.LocateAsync(TestContext.Current.CancellationToken));
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(3, _launcher.Launches.Count);
    }

    [Fact]
    public async Task Retry_starts_over_after_giving_up()
    {
        _launcher.OnLaunch = p => p.Exit(EngineExitCodes.Failed);
        Assert.Null(await LocateAsync());

        _launcher.OnLaunch = p => _probe.Answer(FakeProbe.Ready(p.Id));
        _supervisor.Retry();
        await Eventually.Advance(_time, () => _supervisor.Status.State == SupervisorState.Ready);

        Assert.Equal(4, _launcher.Launches.Count);
        Assert.Equal(1, _supervisor.Status.Attempt);
        Assert.Equal(1004, (await LocateAsync())?.Pid);
    }

    [Fact]
    public async Task An_engine_that_never_answers_times_out_after_15_seconds_per_attempt()
    {
        Assert.Null(await LocateAsync());

        var launches = _launcher.Launches;
        Assert.Equal(3, launches.Count);
        Assert.InRange(launches[1] - launches[0], TimeSpan.FromSeconds(15 + 2), TimeSpan.FromSeconds(15 + 3));
        Assert.Equal(EngineFailure.StartTimeout, _supervisor.Status.Failure);
    }

    [Fact]
    public async Task An_engine_that_exits_because_another_one_runs_waits_for_that_one()
    {
        _launcher.OnLaunch = p =>
        {
            p.Exit(EngineExitCodes.AlreadyRunning);
            ReadyAfter(TimeSpan.FromSeconds(8), 55);
        };

        var engine = await LocateAsync();

        Assert.Equal(55, engine?.Pid);
        Assert.Single(_launcher.Launches);
    }

    [Fact]
    public async Task A_missing_engine_executable_fails_at_once()
    {
        _launcher.Missing = true;

        Assert.Null(await LocateAsync());

        Assert.Equal(new SupervisorStatus(SupervisorState.Failed, 1, 3, Failure: EngineFailure.EngineMissing), _supervisor.Status);
    }

    [Fact]
    public async Task An_engine_of_another_API_version_fails_without_starting_one()
    {
        _probe.Answer(new DiscoveryCheck(DiscoveryStatus.Incompatible, null));

        Assert.Null(await LocateAsync());

        Assert.Empty(_launcher.Launches);
        Assert.Equal(EngineFailure.Incompatible, _supervisor.Status.Failure);
    }

    [Fact]
    public async Task A_lost_engine_is_restarted_after_a_stable_connection_with_every_attempt()
    {
        _launcher.OnLaunch = p => _probe.Answer(FakeProbe.Ready(p.Id));
        await LocateAsync();
        _supervisor.ReportConnected();
        _time.Advance(TimeSpan.FromMinutes(2));

        // It crashed; the first two restarts fail too, the third works: the start-up attempt no longer counts.
        _probe.Answer(new DiscoveryCheck(DiscoveryStatus.ProcessExited, null));
        _launcher.OnLaunch = p =>
        {
            if (_launcher.Launches.Count == 4)
            {
                _probe.Answer(FakeProbe.Ready(p.Id));
            }
            else
            {
                p.Exit(EngineExitCodes.Failed);
            }
        };
        var engine = await LocateAsync();

        Assert.Equal(1004, engine?.Pid);
        Assert.Equal(
            [(1, false), (1, true), (2, true), (3, true)],
            Statuses.Where(s => s.State == SupervisorState.Starting).Select(s => (s.Attempt, s.IsRestart)));
    }

    [Fact]
    public async Task An_engine_that_keeps_stopping_right_after_it_starts_is_not_restarted_forever()
    {
        _launcher.OnLaunch = p => _probe.Answer(FakeProbe.Ready(p.Id));
        for (var i = 1; i <= 3; i++)
        {
            Assert.Equal(1000 + i, (await LocateAsync())?.Pid);
            _supervisor.ReportConnected();
            _time.Advance(TimeSpan.FromSeconds(10));
            _probe.Answer(new DiscoveryCheck(DiscoveryStatus.ProcessExited, null));
        }

        Assert.Null(await LocateAsync());

        Assert.Equal(3, _launcher.Launches.Count);
        Assert.Equal(EngineFailure.EngineLost, _supervisor.Status.Failure);
    }

    [Fact]
    public async Task After_Stop_no_engine_is_started()
    {
        _supervisor.Stop();

        Assert.Null(await _supervisor.LocateAsync(TestContext.Current.CancellationToken));

        Assert.Empty(_launcher.Launches);
        Assert.Equal(0, _probe.Checks);
        Assert.Equal(SupervisorState.Stopped, _supervisor.Status.State);
    }

    [Fact]
    public async Task Stop_ends_a_start_in_progress()
    {
        var locate = _supervisor.LocateAsync(TestContext.Current.CancellationToken).AsTask();
        await Eventually.True(() => _launcher.Launches.Count == 1);

        _supervisor.Stop();

        Assert.Null(await locate);
        Assert.Equal(SupervisorState.Stopped, _supervisor.Status.State);
    }

    [Fact]
    public async Task Concurrent_callers_share_one_start()
    {
        _launcher.OnLaunch = p => ReadyAfter(TimeSpan.FromSeconds(1), p.Id);

        var first = _supervisor.LocateAsync(TestContext.Current.CancellationToken).AsTask();
        var second = _supervisor.LocateAsync(TestContext.Current.CancellationToken).AsTask();
        await Eventually.Advance(_time, () => first.IsCompleted && second.IsCompleted);

        Assert.Equal((await first)?.Pid, (await second)?.Pid);
        Assert.Single(_launcher.Launches);
    }

    private async Task<EngineDiscovery?> LocateAsync()
    {
        var locate = _supervisor.LocateAsync(TestContext.Current.CancellationToken).AsTask();
        await Eventually.Advance(_time, () => locate.IsCompleted);
        return await locate;
    }

    private void ReadyAfter(TimeSpan delay, int pid)
    {
        var timer = _time.CreateTimer(_ => _probe.Answer(FakeProbe.Ready(pid)), null, delay, Timeout.InfiniteTimeSpan);
        lock (_timers)
        {
            _timers.Add(timer);
        }
    }
}
