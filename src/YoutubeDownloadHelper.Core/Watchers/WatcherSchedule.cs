using System.Threading.Channels;

namespace YoutubeDownloadHelper.Core.Watchers;

/// <summary>
/// When each watcher polls next (PLAN.md §5.5), in memory: a watcher is due its interval after its last poll (plus
/// jitter), or at once when it never polled. Polls run one at a time with a random gap between them
/// (<see cref="WatcherOptions.MinPollGap"/>–<see cref="WatcherOptions.MaxPollGap"/>), so watchers due together are
/// staggered. "Check now" (<see cref="Request"/>) skips the gap. Thread-safe.
/// </summary>
public sealed class WatcherSchedule(WatcherOptions options, TimeProvider time)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<long, DateTimeOffset> _due = [];
    private readonly List<long> _requested = [];
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private DateTimeOffset _gapUntil;

    /// <summary>When <paramref name="watcherId"/> polls next, roughly; null while it is disabled or unknown.</summary>
    public DateTimeOffset? NextCheckAt(long watcherId)
    {
        lock (_lock)
        {
            if (_requested.Contains(watcherId))
            {
                return time.GetUtcNow();
            }

            return _due.TryGetValue(watcherId, out var due) ? due : null;
        }
    }

    /// <summary>
    /// (Re)schedules a watcher from what is stored: due its interval after its last poll, or now when it never polled;
    /// not at all while disabled.
    /// </summary>
    public void Set(Watcher watcher)
    {
        ArgumentNullException.ThrowIfNull(watcher);
        lock (_lock)
        {
            if (watcher.Enabled)
            {
                _due[watcher.Id] = watcher.LastCheckedAt is { } last ? last + watcher.Interval : time.GetUtcNow();
            }
            else
            {
                _due.Remove(watcher.Id);
            }
        }

        Wake();
    }

    /// <summary>Polls the watcher as soon as no other poll runs ("Check now"), enabled or not, skipping the gap.</summary>
    public void Request(long watcherId)
    {
        lock (_lock)
        {
            if (!_requested.Contains(watcherId))
            {
                _requested.Add(watcherId);
            }
        }

        Wake();
    }

    /// <summary>Makes an enabled watcher due now (it still waits for the gap).</summary>
    public void DueNow(long watcherId)
    {
        lock (_lock)
        {
            if (_due.ContainsKey(watcherId))
            {
                _due[watcherId] = time.GetUtcNow();
            }
        }

        Wake();
    }

    public void Remove(long watcherId)
    {
        lock (_lock)
        {
            _due.Remove(watcherId);
            _requested.Remove(watcherId);
        }
    }

    /// <summary>Starts with a gap, so the first poll after an engine start is staggered too.</summary>
    public void StartGap()
    {
        lock (_lock)
        {
            _gapUntil = time.GetUtcNow() + Gap();
        }
    }

    /// <summary>
    /// The watcher to poll now: the oldest "Check now" request, else the watcher due first once the gap is over. Otherwise
    /// null, with when to look again (null when nothing is scheduled).
    /// </summary>
    public (long? WatcherId, DateTimeOffset? WakeAt) Next()
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            if (_requested.Count > 0)
            {
                return (_requested[0], null);
            }

            if (_due.Count == 0)
            {
                return (null, null);
            }

            var (id, due) = _due.MinBy(d => (d.Value, d.Key));
            var at = due > _gapUntil ? due : _gapUntil;
            return at <= now ? (id, null) : (null, at);
        }
    }

    /// <summary>
    /// A poll of <paramref name="watcher"/> finished (or <paramref name="watcher"/> is null: it was deleted meanwhile): it
    /// is due again its interval later, plus jitter, and the next poll waits for a new gap.
    /// </summary>
    public void Completed(long watcherId, Watcher? watcher)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            _requested.Remove(watcherId);
            if (watcher is { Enabled: true })
            {
                var jitter = watcher.Interval * (options.IntervalJitter * options.Random.NextDouble());
                _due[watcherId] = now + watcher.Interval + jitter;
            }
            else
            {
                _due.Remove(watcherId);
            }

            _gapUntil = now + Gap();
        }
    }

    /// <summary>A poll could not run (yt-dlp is missing): it is tried again after <paramref name="delay"/>.</summary>
    public void Postpone(long watcherId, TimeSpan delay)
    {
        var at = time.GetUtcNow() + delay;
        lock (_lock)
        {
            var wasRequested = _requested.Remove(watcherId);
            if (_due.ContainsKey(watcherId) || wasRequested)
            {
                _due[watcherId] = at;
            }
        }
    }

    /// <summary>Makes the poller look at the schedule now.</summary>
    public void Wake() => _wake.Writer.TryWrite(true);

    /// <summary>Completes when <see cref="Wake"/> was called (at once if a wake is waiting).</summary>
    internal Task WaitForWakeAsync(CancellationToken cancellationToken) => _wake.Reader.WaitToReadAsync(cancellationToken).AsTask();

    internal void ConsumeWake() => _wake.Reader.TryRead(out _);

    private TimeSpan Gap()
    {
        var min = options.MinPollGap;
        var max = options.MaxPollGap;
        return max <= min ? min : min + ((max - min) * options.Random.NextDouble());
    }
}
