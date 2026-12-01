using System.IO;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Contracts.Discovery;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// The files the app uses (PLAN.md §8): in the per-user data folder, which the engine owns except for the app's own
/// files, and the install folder the app runs from.
/// </summary>
public sealed class AppPaths
{
    public const string LogFilePrefix = "app-";

    /// <param name="dataRoot">The data folder; <c>%LOCALAPPDATA%\YoutubeDownloadHelperData</c> by default.</param>
    /// <param name="installDir">The folder with the executables; the app's own folder by default.</param>
    public AppPaths(string? dataRoot = null, string? installDir = null)
    {
        DataRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(dataRoot) ? DefaultDataRoot : dataRoot);
        InstallDir = Path.GetFullPath(string.IsNullOrWhiteSpace(installDir) ? AppContext.BaseDirectory : installDir);
    }

    public static string DefaultDataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        AppIdentity.DataFolderName);

    public string DataRoot { get; }

    public string InstallDir { get; }

    /// <summary>Whether this is the default data folder (an engine the app starts needs no <c>--Engine:DataRoot</c>).</summary>
    public bool IsDefaultDataRoot => string.Equals(
        Path.TrimEndingDirectorySeparator(DataRoot),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(DefaultDataRoot)),
        StringComparison.OrdinalIgnoreCase);

    /// <summary>The engine's discovery file.</summary>
    public string EngineJson => Path.Combine(DataRoot, EngineDiscovery.FileName);

    public string LogsDir => Path.Combine(DataRoot, "logs");

    /// <summary>The app's own preferences (the last UI language), read before the engine answers.</summary>
    public string PreferencesFile => Path.Combine(DataRoot, "app.json");

    /// <summary>The login window's WebView2 profile (PLAN.md §5.7); deleted on log out.</summary>
    public string WebViewProfileDir => Path.Combine(DataRoot, "webview-profile");

    /// <summary>The engine next to the app (Velopack's <c>current\</c> folder when installed).</summary>
    public string EngineExe => Path.Combine(InstallDir, AppIdentity.EngineExecutableName);
}
