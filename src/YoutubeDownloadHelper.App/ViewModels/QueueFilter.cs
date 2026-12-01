using YoutubeDownloadHelper.Contracts.Queue;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// What the queue table shows: a sidebar entry (PLAN.md §7.1): a <see cref="StatusFilter"/>, or a <see cref="WatcherFilter"/>
/// for each watcher.
/// </summary>
public abstract record QueueFilter
{
    /// <summary>Whether the item belongs in this view.</summary>
    public abstract bool Matches(ItemInfo item);
}

/// <summary>The status filters of the sidebar.</summary>
public enum StatusFilterKind
{
    /// <summary>The queue and the history.</summary>
    All,

    /// <summary>Running: resolving, downloading or post-processing.</summary>
    Downloading,

    /// <summary>Waiting for their turn.</summary>
    Queued,

    Paused,

    /// <summary>Waiting for a retry, a login or a tool update.</summary>
    Waiting,

    /// <summary>The history: completed and skipped (already downloaded).</summary>
    Completed,

    Failed,
}

public sealed record StatusFilter(StatusFilterKind Kind) : QueueFilter
{
    public static IReadOnlyList<StatusFilter> All { get; } = [.. Enum.GetValues<StatusFilterKind>().Select(k => new StatusFilter(k))];

    public override bool Matches(ItemInfo item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Kind == StatusFilterKind.All || KindOf(item.State) == Kind;
    }

    /// <summary>The filter a state is counted in (never <see cref="StatusFilterKind.All"/>).</summary>
    public static StatusFilterKind KindOf(ItemState state) => state switch
    {
        ItemState.Resolving or ItemState.Downloading or ItemState.PostProcessing or ItemState.Recording => StatusFilterKind.Downloading,
        ItemState.Paused => StatusFilterKind.Paused,
        ItemState.WaitingRetry or ItemState.WaitingAuth or ItemState.WaitingToolFix or ItemState.WaitingForStream => StatusFilterKind.Waiting,
        ItemState.Completed or ItemState.Skipped => StatusFilterKind.Completed,
        ItemState.Failed => StatusFilterKind.Failed,
        _ => StatusFilterKind.Queued,
    };
}

/// <summary>A watcher's entry in the sidebar: the items it queued (PLAN.md §7.1).</summary>
public sealed record WatcherFilter(long WatcherId) : QueueFilter
{
    public override bool Matches(ItemInfo item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.WatcherId == WatcherId;
    }
}
