using System.IO;
using System.Security;
using Microsoft.Win32;
using YoutubeDownloadHelper.Contracts;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>"Start with Windows" (PLAN.md §9), so view models can be tested without the registry.</summary>
public interface IAutostart
{
    /// <summary>Whether the app starts with Windows.</summary>
    bool IsEnabled { get; }

    /// <summary>Turns starting with Windows on or off; false when the registry could not be written.</summary>
    bool Set(bool enabled);
}

/// <summary>
/// The <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c> entry: <c>"…\YoutubeDownloadHelper.exe" --minimized</c>
/// from the install folder (Velopack's <c>current\</c>, stable across updates). An entry that points elsewhere (an old
/// install) counts as on, and turning it on rewrites it.
/// </summary>
public sealed class RegistryAutostart : IAutostart
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public const string ValueName = AppIdentity.InternalName;

    private readonly string _keyPath;

    /// <param name="paths">The app's folders: the entry starts the app in <see cref="AppPaths.InstallDir"/>.</param>
    /// <param name="keyPath">The key under HKCU (tests use their own).</param>
    public RegistryAutostart(AppPaths paths, string keyPath = RunKeyPath)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _keyPath = keyPath;
        Command = Quote(Path.Combine(paths.InstallDir, AppIdentity.AppExecutableName)) + " " + AppOptions.MinimizedArg;
    }

    /// <summary>The command the entry runs.</summary>
    public string Command { get; }

    public bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(_keyPath);
                return key?.GetValue(ValueName) is string { Length: > 0 };
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }
    }

    public bool Set(bool enabled)
    {
        try
        {
            if (enabled)
            {
                using var key = Registry.CurrentUser.CreateSubKey(_keyPath);
                key.SetValue(ValueName, Command, RegistryValueKind.String);
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: true);
                key?.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private static string Quote(string path) => "\"" + path + "\"";
}
