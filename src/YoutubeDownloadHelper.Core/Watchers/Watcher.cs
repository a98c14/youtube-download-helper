using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Watchers;
using YoutubeDownloadHelper.Core.Persistence;
using YoutubeDownloadHelper.Core.Queue;

namespace YoutubeDownloadHelper.Core.Watchers;

/// <summary>The sources of a watcher (PLAN.md §5.5): a channel's tabs and members-only uploads, or a playlist.</summary>
[Flags]
public enum WatcherTabs
{
    None = 0,

    /// <summary>The channel's Videos tab.</summary>
    Videos = 1,

    /// <summary>The channel's Shorts tab.</summary>
    Shorts = 2,

    /// <summary>The channel's Live tab, finished streams only.</summary>
    PastStreams = 4,

    /// <summary>The channel's members-only uploads playlist (<c>UUMO</c> + the channel id's suffix).</summary>
    MembersOnly = 8,

    /// <summary>The playlist of a <see cref="WatcherKind.Playlist"/> watcher.</summary>
    Playlist = 16,
}

/// <summary>An immutable copy of a watcher, taken by the <see cref="WatcherManager"/>.</summary>
public sealed record Watcher
{
    public required long Id { get; init; }

    public required string Url { get; init; }

    public string? ChannelId { get; init; }

    public string? PlaylistId { get; init; }

    public string? Title { get; init; }

    public required WatcherKind Kind { get; init; }

    public required WatcherIncludes Include { get; init; }

    public required string PresetId { get; init; }

    public string? FolderOverride { get; init; }

    /// <summary>The items it queues also get a transcript (PLAN.md §5.8).</summary>
    public bool Transcript { get; init; }

    public required int IntervalMinutes { get; init; }

    public required bool Enabled { get; init; }

    public required WatcherBackfill Backfill { get; init; }

    public int? BackfillCount { get; init; }

    public WatcherTabs SeededTabs { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? LastCheckedAt { get; init; }

    public EngineMessage? LastError { get; init; }

    public bool NeedsLogin { get; init; }

    /// <summary>When it polls next (in memory, <see cref="WatcherSchedule"/>); null while disabled or not scheduled.</summary>
    public DateTimeOffset? NextCheckAt { get; init; }

    public TimeSpan Interval => TimeSpan.FromMinutes(IntervalMinutes);

    /// <summary>The sources it polls: the included tabs of a channel, or the playlist.</summary>
    public WatcherTabs Tabs => Kind == WatcherKind.Playlist ? WatcherTabs.Playlist : TabsOf(Include);

    public static WatcherTabs TabsOf(WatcherIncludes include)
    {
        ArgumentNullException.ThrowIfNull(include);
        return (include.Videos ? WatcherTabs.Videos : WatcherTabs.None)
            | (include.Shorts ? WatcherTabs.Shorts : WatcherTabs.None)
            | (include.PastStreams ? WatcherTabs.PastStreams : WatcherTabs.None)
            | (include.MembersOnly ? WatcherTabs.MembersOnly : WatcherTabs.None);
    }

    public static Watcher From(WatcherEntity e, DateTimeOffset? nextCheckAt = null) => new()
    {
        Id = (e ?? throw new ArgumentNullException(nameof(e))).Id,
        Url = e.Url,
        ChannelId = e.ChannelId,
        PlaylistId = e.PlaylistId,
        Title = e.Title,
        Kind = e.Kind,
        Include = new WatcherIncludes(e.IncludeVideos, e.IncludeShorts, e.IncludePastStreams, e.IncludeMembersOnly),
        PresetId = e.PresetId,
        FolderOverride = e.FolderOverride,
        Transcript = e.Transcript,
        IntervalMinutes = e.IntervalMinutes,
        Enabled = e.Enabled,
        Backfill = e.Backfill,
        BackfillCount = e.BackfillCount,
        SeededTabs = e.SeededTabs,
        CreatedAt = e.CreatedAt,
        LastCheckedAt = e.LastCheckedAt,
        LastError = e.LastErrorCode is null ? null : new EngineMessage(e.LastErrorCode, ErrorArgs.Read(e.LastErrorArgsJson), e.LastErrorMessage ?? e.LastErrorCode),
        NeedsLogin = e.NeedsLogin,
        NextCheckAt = nextCheckAt,
    };
}
