using YoutubeDownloadHelper.Contracts.Messages;

namespace YoutubeDownloadHelper.Contracts.Watchers;

/// <summary><c>watcher.updated</c>: a watcher was created or changed, or its status changed (a poll finished).</summary>
public sealed record WatcherUpdatedData(WatcherInfo Watcher);

/// <summary><c>watcher.removed</c>: a watcher was deleted. The items it queued stay, with no watcher.</summary>
public sealed record WatcherRemovedData(long WatcherId);

/// <summary><c>watcher.checked</c>: a poll finished (after the <c>watcher.updated</c> with its status).</summary>
/// <param name="WatcherId">The watcher.</param>
/// <param name="NewItemIds">The items it queued, oldest video first; their <c>item.added</c> events came before.</param>
/// <param name="Error">Why part of the poll failed; null when it all worked.</param>
/// <param name="NeedsLogin">The members-only uploads could not be listed.</param>
public sealed record WatcherCheckedData(long WatcherId, IReadOnlyList<long> NewItemIds, EngineMessage? Error, bool NeedsLogin);
