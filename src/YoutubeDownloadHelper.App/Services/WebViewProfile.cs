using System.IO;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// The WebView2 profile (<c>data\webview-profile\</c>, PLAN.md §5.7, §8): separate from the user's browser, and used by
/// one WebView2 at a time. The login window holds <see cref="UseAsync"/> while it is open; the background cookie refresh
/// (#57) takes it the same way, so a log out never deletes the profile under a running WebView2.
/// </summary>
public sealed class WebViewProfile(string folder, TimeProvider? time = null) : IDisposable
{
    private readonly SemaphoreSlim _inUse = new(1, 1);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public string Folder { get; } = folder;

    /// <summary>How long a delete keeps trying while the browser processes of a closed WebView2 still hold files.</summary>
    public TimeSpan DeleteTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Waits until no other WebView2 uses the profile; dispose the result to let the next one in.</summary>
    public async Task<IDisposable> UseAsync(CancellationToken cancellationToken = default)
    {
        await _inUse.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Release(_inUse);
    }

    /// <summary>
    /// Takes the profile only when no other WebView2 uses it (the background cookie refresh skips a run rather than wait
    /// for the login window); null when it is in use. Dispose the result to let the next one in.
    /// </summary>
    public IDisposable? TryUse() => _inUse.Wait(0) ? new Release(_inUse) : null;

    /// <summary>Deletes the profile once nothing uses it; false when its files stayed locked.</summary>
    public async Task<bool> DeleteAsync(CancellationToken cancellationToken = default)
    {
        using var use = await UseAsync(cancellationToken).ConfigureAwait(false);
        var deadline = _time.GetUtcNow() + DeleteTimeout;
        while (true)
        {
            try
            {
                if (Directory.Exists(Folder))
                {
                    Directory.Delete(Folder, recursive: true);
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The msedgewebview2 processes of a closed WebView2 exit a moment after it is disposed.
                if (_time.GetUtcNow() >= deadline)
                {
                    return false;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), _time, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public void Dispose() => _inUse.Dispose();

    private sealed class Release(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }
        }
    }
}
