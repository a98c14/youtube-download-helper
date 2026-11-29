using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Client.Discovery;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>Checks the engine named by the discovery file (<see cref="EngineDiscoveryFile.CheckAsync"/>).</summary>
public interface IEngineProbe
{
    Task<DiscoveryCheck> CheckAsync(CancellationToken cancellationToken);
}

/// <summary>Starts <c>YoutubeDownloadHelper.Engine.exe</c>.</summary>
public interface IEngineLauncher
{
    /// <summary>The engine's file, for messages.</summary>
    string EnginePath { get; }

    /// <summary>Starts an engine process; throws <see cref="EngineLaunchException"/> when it cannot be started.</summary>
    IEngineProcess Launch();
}

/// <summary>An engine process the app started.</summary>
public interface IEngineProcess : IDisposable
{
    int Id { get; }

    bool HasExited { get; }

    /// <summary>The exit code (<see cref="Contracts.Discovery.EngineExitCodes"/>), once it has exited.</summary>
    int? ExitCode { get; }
}

/// <summary>The engine executable is missing or cannot be run.</summary>
public sealed class EngineLaunchException : Exception
{
    public EngineLaunchException()
    {
    }

    public EngineLaunchException(string message)
        : base(message)
    {
    }

    public EngineLaunchException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The discovery file at a path, checked with a short health call.</summary>
public sealed class DiscoveryFileProbe(string path, EngineClientOptions? clientOptions = null) : IEngineProbe
{
    public Task<DiscoveryCheck> CheckAsync(CancellationToken cancellationToken) =>
        EngineDiscoveryFile.CheckAsync(path, clientOptions, TimeSpan.FromSeconds(3), cancellationToken);
}

/// <summary>What an engine the app starts is started with.</summary>
/// <param name="EnginePath">The executable.</param>
/// <param name="DataRoot">Passed as <c>--Engine:DataRoot</c>, when not the default data folder.</param>
/// <param name="FakeToolsPath">Passed as the yt-dlp, ffmpeg and Deno overrides (UI development).</param>
public sealed record EngineLaunchOptions(string EnginePath, string? DataRoot = null, string? FakeToolsPath = null)
{
    public static EngineLaunchOptions From(AppOptions options, AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(paths);
        return new EngineLaunchOptions(
            options.EnginePath is { } engine ? Path.GetFullPath(engine) : paths.EngineExe,
            paths.IsDefaultDataRoot ? null : paths.DataRoot,
            options.FakeToolsPath is { } fake ? Path.GetFullPath(fake) : null);
    }

    /// <summary>The engine's command line (its <c>Engine</c> configuration section, PLAN.md §6.1).</summary>
    public IReadOnlyList<string> Arguments()
    {
        var args = new List<string>();
        if (DataRoot is not null)
        {
            args.Add($"--Engine:DataRoot={DataRoot}");
        }

        if (FakeToolsPath is not null)
        {
            foreach (var tool in (string[])["YtDlp", "Ffmpeg", "Deno"])
            {
                args.Add($"--Engine:Tools:{tool}={FakeToolsPath}");
            }
        }

        return args;
    }
}

/// <summary>
/// Starts the engine hidden, as a process of its own: it is not tied to the app, so it keeps running when the app exits
/// or crashes (PLAN.md §7.4).
/// </summary>
public sealed class ProcessEngineLauncher(EngineLaunchOptions options) : IEngineLauncher
{
    public string EnginePath => options.EnginePath;

    public IEngineProcess Launch()
    {
        if (!File.Exists(options.EnginePath))
        {
            throw new EngineLaunchException($"{options.EnginePath} does not exist.");
        }

        var start = new ProcessStartInfo(options.EnginePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(options.EnginePath) ?? AppContext.BaseDirectory,
        };
        foreach (var arg in options.Arguments())
        {
            start.ArgumentList.Add(arg);
        }

        try
        {
            var process = Process.Start(start) ?? throw new EngineLaunchException($"{options.EnginePath} did not start.");
            return new SystemEngineProcess(process);
        }
        catch (Win32Exception ex)
        {
            throw new EngineLaunchException($"{options.EnginePath} could not be started.", ex);
        }
    }

    private sealed class SystemEngineProcess(Process process) : IEngineProcess
    {
        public int Id { get; } = process.Id;

        public bool HasExited => process.HasExited;

        public int? ExitCode => process.HasExited ? process.ExitCode : null;

        public void Dispose() => process.Dispose();
    }
}
