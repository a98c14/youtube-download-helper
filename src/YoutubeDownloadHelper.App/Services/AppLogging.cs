using System.Globalization;
using System.IO;
using System.Text;
using Serilog;
using Serilog.Events;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// The app's log (PLAN.md §10): <c>logs\app-&lt;yyyyMMdd&gt;.log</c> in the data folder, daily (also rolled at 1 GB),
/// kept 14 days, formatted with the invariant culture. The app never logs the API token or cookies: the discovery
/// record is logged by its fields, never as a whole.
/// </summary>
public static class AppLogging
{
    public static Serilog.Core.Logger Create(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("System.Net.Http", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(paths.LogsDir, AppPaths.LogFilePrefix + ".log"),
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}",
                formatProvider: CultureInfo.InvariantCulture,
                rollingInterval: RollingInterval.Day,
                rollOnFileSizeLimit: true,
                retainedFileCountLimit: null,
                retainedFileTimeLimit: TimeSpan.FromDays(14),
                encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            .CreateLogger();
    }
}
