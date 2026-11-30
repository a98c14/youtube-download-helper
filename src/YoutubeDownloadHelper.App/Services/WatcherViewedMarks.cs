namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// Per watcher, the newest item the user has seen in its sidebar entry, so the sidebar can count the items it queued
/// since ("N new", PLAN.md §7.1). Kept in <c>app.json</c>; without a store (tests of other things) only in memory.
/// </summary>
public sealed class WatcherViewedMarks
{
    private readonly AppPreferencesStore? _store;
    private readonly Dictionary<long, long> _marks;

    public WatcherViewedMarks(AppPreferencesStore? store = null)
    {
        _store = store;
        _marks = new Dictionary<long, long>(store?.Load().WatcherViewed ?? new Dictionary<long, long>());
    }

    /// <summary>The newest item id seen of the watcher; 0 when none was.</summary>
    public long Get(long watcherId) => _marks.GetValueOrDefault(watcherId);

    /// <summary>Records that the user has seen the watcher's items up to <paramref name="itemId"/>.</summary>
    public void Set(long watcherId, long itemId)
    {
        if (_marks.GetValueOrDefault(watcherId) >= itemId)
        {
            return;
        }

        _marks[watcherId] = itemId;
        Save();
    }

    /// <summary>Forgets a deleted watcher.</summary>
    public void Forget(long watcherId)
    {
        if (_marks.Remove(watcherId))
        {
            Save();
        }
    }

    private void Save()
    {
        var marks = new Dictionary<long, long>(_marks);
        _store?.Update(p => p with { WatcherViewed = marks });
    }
}
