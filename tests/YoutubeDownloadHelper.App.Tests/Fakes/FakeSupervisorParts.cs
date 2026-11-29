using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client.Discovery;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Contracts.Discovery;

namespace YoutubeDownloadHelper.App.Tests.Fakes;

/// <summary>A discovery check the test decides; <see cref="DiscoveryStatus.Missing"/> until told otherwise.</summary>
public sealed class FakeProbe : IEngineProbe
{
    private volatile DiscoveryCheck _next = Missing;

    public static DiscoveryCheck Missing { get; } = new(DiscoveryStatus.Missing, null);

    public int Checks { get; private set; }

    public static DiscoveryCheck Ready(int pid = 4242) =>
        new(DiscoveryStatus.Ready, new EngineDiscovery(ApiRoutes.Version, "http://127.0.0.1:47815", "token-" + pid, pid, "1.0.0"));

    public void Answer(DiscoveryCheck check) => _next = check;

    public Task<DiscoveryCheck> CheckAsync(CancellationToken cancellationToken)
    {
        Checks++;
        return Task.FromResult(_next);
    }
}

/// <summary>Records launches; each one runs <see cref="OnLaunch"/>, which decides what the "engine" does.</summary>
public sealed class FakeLauncher(TimeProvider time) : IEngineLauncher
{
    private readonly List<DateTimeOffset> _launches = [];

    public string EnginePath => @"C:\Program Files\Fake\" + AppIdentity.EngineExecutableName;

    /// <summary>Called with each new process; by default it keeps running and never gets ready.</summary>
    public Action<FakeProcess> OnLaunch { get; set; } = _ => { };

    /// <summary>Launch throws <see cref="EngineLaunchException"/> (a missing executable).</summary>
    public bool Missing { get; set; }

    public IReadOnlyList<DateTimeOffset> Launches
    {
        get
        {
            lock (_launches)
            {
                return [.. _launches];
            }
        }
    }

    public IEngineProcess Launch()
    {
        if (Missing)
        {
            throw new EngineLaunchException("missing");
        }

        lock (_launches)
        {
            _launches.Add(time.GetUtcNow());
        }

        var process = new FakeProcess(1000 + Launches.Count);
        OnLaunch(process);
        return process;
    }
}

public sealed class FakeProcess(int id) : IEngineProcess
{
    public int Id { get; } = id;

    public bool HasExited => ExitCode is not null;

    public int? ExitCode { get; set; }

    public void Exit(int code) => ExitCode = code;

    public void Dispose()
    {
    }
}
