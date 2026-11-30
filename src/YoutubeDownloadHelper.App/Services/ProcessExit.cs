using System.Diagnostics;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>Waits for another process to exit.</summary>
public static class ProcessExit
{
    /// <summary>True when the process exited (or never ran) within <paramref name="timeout"/>.</summary>
    public static async Task<bool> WaitAsync(int pid, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            // Not running.
            return true;
        }

        using (process)
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timer.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(timer.Token);
                return true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // The process cannot be watched (gone, or no access): Velopack's kill remains the safety net.
                return process.HasExitedSafe();
            }
        }
    }

    private static bool HasExitedSafe(this Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
