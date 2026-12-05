using YoutubeDownloadHelper.Contracts.Watchers;
using YoutubeDownloadHelper.Core.Watchers;

namespace YoutubeDownloadHelper.Core.Persistence;

/// <summary>
/// A channel or playlist subscription (table <c>watchers</c>, PLAN.md §5.5). Written by the
/// <see cref="WatcherManager"/>; deleting one goes through the queue actor, which clears the <c>watcher_id</c> of its items.
/// </summary>
public sealed class WatcherEntity : Entity
{
    public const int DefaultIntervalMinutes = WatcherLimits.DefaultIntervalMinutes;

    /// <summary>The URL as given, without a channel tab (<see cref="WatcherSources"/> adds the tabs).</summary>
    public required string Url { get; set; }

    public string? ChannelId { get; set; }

    /// <summary>The playlist id of a <see cref="WatcherKind.Playlist"/> watcher.</summary>
    public string? PlaylistId { get; set; }

    public string? Title { get; set; }

    public WatcherKind Kind { get; set; }

    public bool IncludeVideos { get; set; } = true;

    public bool IncludeShorts { get; set; }

    public bool IncludePastStreams { get; set; }

    public bool IncludeMembersOnly { get; set; }

    public required string PresetId { get; set; }

    public string? FolderOverride { get; set; }

    /// <summary>The items it queues also get a transcript (PLAN.md §5.8).</summary>
    public bool Transcript { get; set; }

    public int IntervalMinutes { get; set; } = DefaultIntervalMinutes;

    public bool Enabled { get; set; } = true;

    public WatcherBackfill Backfill { get; set; } = WatcherBackfill.None;

    /// <summary>N for <see cref="WatcherBackfill.LastN"/>.</summary>
    public int? BackfillCount { get; set; }

    /// <summary>
    /// The sources whose current entries have been recorded (as seen, or queued by the backfill). A source's first
    /// successful listing records them; later listings queue what is new (<see cref="WatcherDiff"/>).
    /// </summary>
    public WatcherTabs SeededTabs { get; set; }

    /// <summary>When the last poll finished.</summary>
    public DateTimeOffset? LastCheckedAt { get; set; }

    /// <summary>Why part of the last poll failed: a stable message code, e.g. <c>error.transient.network</c>.</summary>
    public string? LastErrorCode { get; set; }

    /// <summary>The message args as a JSON object.</summary>
    public string? LastErrorArgsJson { get; set; }

    /// <summary>English fallback message.</summary>
    public string? LastErrorMessage { get; set; }

    /// <summary>The members-only uploads could not be listed on the last poll (not logged in, or an auth error).</summary>
    public bool NeedsLogin { get; set; }

    public string AccountId { get; set; } = Accounts.Default;
}
