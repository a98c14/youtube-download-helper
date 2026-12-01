using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Web.WebView2.Core;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>How an install of the WebView2 runtime ended.</summary>
public enum WebView2InstallOutcome
{
    /// <summary>The runtime is installed now.</summary>
    Installed,

    /// <summary>The bootstrapper could not be downloaded (offline, blocked).</summary>
    DownloadFailed,

    /// <summary>The bootstrapper ran but the runtime is still missing (it failed, or the user cancelled it).</summary>
    InstallFailed,
}

/// <summary>
/// The Microsoft Edge WebView2 runtime that the login window and the cookie refresh need (PLAN.md §9): present on
/// Windows 11 and most Windows 10 machines; the first-run wizard installs it when it is missing. Behind an interface so
/// the wizard is tested without the network or an installer.
/// </summary>
public interface IWebView2Runtime
{
    /// <summary>Whether the runtime is installed.</summary>
    bool IsInstalled { get; }

    /// <summary>Downloads and runs the Evergreen bootstrapper, and waits until it is done.</summary>
    Task<WebView2InstallOutcome> InstallAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// The real runtime: found with <c>CoreWebView2Environment.GetAvailableBrowserVersionString</c>, installed with
/// Microsoft's Evergreen bootstrapper (<c>MicrosoftEdgeWebview2Setup.exe /silent /install</c>). Without admin rights the
/// bootstrapper installs for the current user, so no UAC prompt is needed.
/// </summary>
public sealed partial class EvergreenWebView2Runtime(ILogger<EvergreenWebView2Runtime>? logger = null) : IWebView2Runtime
{
    /// <summary>Microsoft's permanent link to the Evergreen bootstrapper.</summary>
    public static Uri BootstrapperUrl { get; } = new("https://go.microsoft.com/fwlink/p/?LinkId=2124703");

    public const string BootstrapperArguments = "/silent /install";

    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    public bool IsInstalled
    {
        get
        {
            try
            {
                return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
            }
            catch (WebView2RuntimeNotFoundException)
            {
                return false;
            }
        }
    }

    public async Task<WebView2InstallOutcome> InstallAsync(CancellationToken cancellationToken = default)
    {
        if (IsInstalled)
        {
            return WebView2InstallOutcome.Installed;
        }

        var folder = Path.Combine(Path.GetTempPath(), "YoutubeDownloadHelper-WebView2-" + Guid.NewGuid().ToString("N"));
        var setup = Path.Combine(folder, "MicrosoftEdgeWebview2Setup.exe");
        try
        {
            try
            {
                Directory.CreateDirectory(folder);
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                await using var source = await http.GetStreamAsync(BootstrapperUrl, cancellationToken);
                await using var target = File.Create(setup);
                await source.CopyToAsync(target, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException
                && !cancellationToken.IsCancellationRequested)
            {
                LogDownloadFailed(_logger, ex);
                return WebView2InstallOutcome.DownloadFailed;
            }

            try
            {
                using var process = Process.Start(new ProcessStartInfo(setup, BootstrapperArguments) { UseShellExecute = false })
                    ?? throw new InvalidOperationException("The bootstrapper did not start.");
                await process.WaitForExitAsync(cancellationToken);
                LogBootstrapperExited(_logger, process.ExitCode);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                LogInstallFailed(_logger, ex);
                return WebView2InstallOutcome.InstallFailed;
            }

            return IsInstalled ? WebView2InstallOutcome.Installed : WebView2InstallOutcome.InstallFailed;
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A temp folder left behind is harmless.
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not download the WebView2 bootstrapper")]
    private static partial void LogDownloadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The WebView2 bootstrapper exited with code {ExitCode}")]
    private static partial void LogBootstrapperExited(ILogger logger, int exitCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not run the WebView2 bootstrapper")]
    private static partial void LogInstallFailed(ILogger logger, Exception exception);
}
