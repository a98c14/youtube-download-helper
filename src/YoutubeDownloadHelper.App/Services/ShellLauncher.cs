using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>Opens things in Windows (Explorer), so view models can be tested without doing it.</summary>
public interface IShellLauncher
{
    /// <summary>Opens a folder in Explorer, creating it first; false when that failed.</summary>
    bool OpenFolder(string path);
}

public sealed class ShellLauncher : IShellLauncher
{
    public bool OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return false;
        }
    }
}
