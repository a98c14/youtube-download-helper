using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using YoutubeDownloadHelper.Contracts;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// One app per Windows session and data folder (PLAN.md §7.4): a named mutex held for the life of the process, and a
/// named event the first instance waits on. A second launch sets the event, so the first one shows its window, and
/// exits. Both objects are session-local and user-only; a data folder of its own (development) is an app of its own.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const int AsfwAny = -1;

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private readonly RegisteredWaitHandle _wait;
    private int _disposed;

    private SingleInstance(Mutex mutex, EventWaitHandle activate)
    {
        _mutex = mutex;
        _activate = activate;
        _wait = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => Activated?.Invoke(this, EventArgs.Empty), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Another launch asked this instance to show itself. Raised on a thread-pool thread.</summary>
    public event EventHandler? Activated;

    /// <summary>The base name of the mutex and the event for a data folder.</summary>
    public static string NameFor(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);

        // Windows paths are case-insensitive.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot)).ToUpperInvariant()));
        return $"{AppIdentity.InternalName}.App.{Convert.ToHexString(hash, 0, 8)}";
    }

    /// <summary>This process's instance, or null when another one runs (then call <see cref="ActivateExisting"/>).</summary>
    public static SingleInstance? TryAcquire(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var options = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true };
        EventWaitHandle? activate = null;
        try
        {
            // The event first: by the time a second launch sees the mutex, the event it signals exists.
            activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate", options, out _);
            var mutex = new Mutex(initiallyOwned: false, name + ".Mutex", options, out var createdNew);
            if (createdNew)
            {
                return new SingleInstance(mutex, activate);
            }

            mutex.Dispose();
            activate.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            // Someone else's object with this name: treat the app as running elsewhere.
            activate?.Dispose();
            return null;
        }
    }

    /// <summary>Asks the running instance to show its window; false when it could not be reached.</summary>
    public static bool ActivateExisting(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        // This process was just launched by the user, so it may bring a window to the front; pass that on.
        AllowSetForegroundWindow(AsfwAny);
        var options = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true };
        try
        {
            using var activate = EventWaitHandle.OpenExisting(name + ".Activate", options);
            return activate.Set();
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _wait.Unregister(null);
        _activate.Dispose();
        _mutex.Dispose();
    }

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
