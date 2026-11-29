using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Core.Events;

namespace YoutubeDownloadHelper.Core.Watchers;

/// <summary>A watcher was created or changed, or a poll changed its status (<c>watcher.updated</c>).</summary>
public sealed record WatcherUpdatedEvent(Watcher Watcher) : EngineEvent;

/// <summary>A watcher was deleted (<c>watcher.removed</c>); its items stay, with no watcher.</summary>
public sealed record WatcherRemovedEvent(long WatcherId) : EngineEvent;

/// <summary>
/// A poll finished (<c>watcher.checked</c>), after the <see cref="WatcherUpdatedEvent"/> with its status. The items it
/// queued (<paramref name="NewItemIds"/>, oldest video first) published their <c>item.added</c> before.
/// </summary>
/// <param name="Watcher">The watcher as it is after the poll.</param>
/// <param name="NewItemIds">The items it queued.</param>
/// <param name="Error">Why part of the poll failed; null when it all worked.</param>
public sealed record WatcherCheckedEvent(Watcher Watcher, IReadOnlyList<long> NewItemIds, EngineMessage? Error) : EngineEvent;
