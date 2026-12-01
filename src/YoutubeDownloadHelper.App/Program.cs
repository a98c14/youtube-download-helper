using Microsoft.Extensions.Logging;
using Serilog.Extensions.Logging;
using Velopack;
using YoutubeDownloadHelper.App.Services;

namespace YoutubeDownloadHelper.App;

public static partial class Program
{
    /// <summary>
    /// Checks for a running app before WPF starts (PLAN.md §7.4): a second launch shows the first one's window and
    /// exits.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // First (docs/spikes/velopack.md): Velopack starts the exe with its own arguments to run a hook, and exits
        // the process after it. It also sets the AUMID (velopack.YoutubeDownloadHelper) that toasts use. Updates
        // are applied only by the app after it stops the engine (PLAN.md §9), never at startup, where Update.exe
        // would hard-kill an engine left running.
        VelopackApp.Build()
            .SetArgs(args)
            .SetAutoApplyOnStartup(false)
            .OnBeforeUninstallFastCallback(_ => UninstallCleanup.Run())
            .Run();

        var options = AppOptions.Parse(args);
        var paths = new AppPaths(options.DataRoot);
        var name = SingleInstance.NameFor(paths.DataRoot);
        using var instance = SingleInstance.TryAcquire(name);
        if (instance is null)
        {
            // The first instance may be creating its objects right now.
            for (var i = 0; i < 20 && !SingleInstance.ActivateExisting(name); i++)
            {
                Thread.Sleep(100);
            }

            return 0;
        }

        using var log = AppLogging.Create(paths);
        using var loggerFactory = new SerilogLoggerFactory(log);
        var logger = loggerFactory.CreateLogger(typeof(Program));
        LogStarting(logger, typeof(Program).Assembly.GetName().Version?.ToString() ?? "?", paths.DataRoot, options.Minimized);
        if (options.Ignored.Count > 0)
        {
            LogIgnoredArgs(logger, options.Ignored);
        }

        try
        {
            var app = new App(options, paths, instance, loggerFactory);
            app.InitializeComponent();
            var exitCode = app.Run();
            LogExited(logger, exitCode);
            return exitCode;
        }
        catch (Exception ex)
        {
            LogFatal(logger, ex);
            return 1;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "App {Version} starting (data folder {DataRoot}, minimized {Minimized})")]
    private static partial void LogStarting(ILogger logger, string version, string dataRoot, bool minimized);

    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored command-line arguments: {Args}")]
    private static partial void LogIgnoredArgs(ILogger logger, IReadOnlyList<string> args);

    [LoggerMessage(Level = LogLevel.Information, Message = "App exited with code {ExitCode}")]
    private static partial void LogExited(ILogger logger, int exitCode);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The app failed")]
    private static partial void LogFatal(ILogger logger, Exception exception);
}
