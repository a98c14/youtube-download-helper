using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>Opens things in Windows (Explorer), so view models can be tested without doing it.</summary>
public interface IShellLauncher
{
    /// <summary>Opens a folder in Explorer, creating it first; false when that failed.</summary>
    bool OpenFolder(string path);

    /// <summary>Opens a file with its default app; false when it is missing or that failed.</summary>
    bool OpenFile(string path);

    /// <summary>Opens Explorer on the file's folder with the file selected; false when it is missing or that failed.</summary>
    bool ShowInFolder(string path);
}

public sealed class ShellLauncher : IShellLauncher
{
    public bool OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            return Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool OpenFile(string path) =>
        File.Exists(path) && Start(new ProcessStartInfo(path) { UseShellExecute = true });

    public bool ShowInFolder(string path)
    {
        if (!File.Exists(path))
        {
            var folder = Path.GetDirectoryName(path);
            return folder is not null && Directory.Exists(folder) && Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }

        // Explorer's own syntax; a Windows path cannot contain a quote.
        return Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = false });
    }

    private static bool Start(ProcessStartInfo info)
    {
        try
        {
            using var process = Process.Start(info);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
