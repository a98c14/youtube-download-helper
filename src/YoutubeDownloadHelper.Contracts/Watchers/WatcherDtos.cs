using YoutubeDownloadHelper.Contracts.Messages;

namespace YoutubeDownloadHelper.Contracts.Watchers;

/// <summary>What a watcher follows (PLAN.md §5.5).</summary>
public enum WatcherKind
{
    /// <summary>A channel: its Videos, Shorts and Live tabs and its members-only uploads, as <see cref="WatcherIncludes"/> says.</summary>
    Channel,

    /// <summary>A playlist: its entries (the first <see cref="WatcherLimits.ListingEnd"/>); <see cref="WatcherIncludes"/> is not used.</summary>
    Playlist,
}

/// <summary>What a new watcher does with the videos already there (PLAN.md §5.5).</summary>
public enum WatcherBackfill
{
    /// <summary>Nothing: only videos that appear later are downloaded.</summary>
    None,

    /// <summary>The newest <see cref="WatcherInfo.BackfillCount"/> videos already there are downloaded too.</summary>
    LastN,
}

/// <summary>Which parts of a channel a watcher polls.</summary>
/// <param name="Videos">The Videos tab.</param>
/// <param name="Shorts">The Shorts tab.</param>
/// <param name="PastStreams">The Live tab, finished streams only.</param>
/// <param name="MembersOnly">The members-only uploads (needs a login with a membership).</param>
public sealed record WatcherIncludes(bool Videos = true, bool Shorts = false, bool PastStreams = false, bool MembersOnly = false);

/// <summary>Limits of the watcher endpoints.</summary>
public static class WatcherLimits
{
    /// <summary>The default <see cref="WatcherInfo.IntervalMinutes"/>.</summary>
    public const int DefaultIntervalMinutes = 60;

    /// <summary>The shortest <see cref="WatcherInfo.IntervalMinutes"/> (bot-detection risk, PLAN.md §13).</summary>
    public const int MinIntervalMinutes = 30;

    /// <summary>The longest <see cref="WatcherInfo.IntervalMinutes"/> (one week).</summary>
    public const int MaxIntervalMinutes = 7 * 24 * 60;

    /// <summary>How many of the newest entries each poll lists per tab (<c>--playlist-end</c>).</summary>
    public const int ListingEnd = 30;

    /// <summary>The largest <see cref="WatcherInfo.BackfillCount"/>: a poll sees no more than <see cref="ListingEnd"/> per tab.</summary>
    public const int MaxBackfillCount = ListingEnd;
}

/// <summary>A watcher (<c>GET</c> <see cref="ApiRoutes.Watchers"/>, PLAN.md §5.5).</summary>
/// <param name="Id">The watcher's id; items it queued have it as <c>ItemInfo.WatcherId</c>.</param>
/// <param name="Url">The channel or playlist URL as given (a channel tab URL without its tab).</param>
/// <param name="ChannelId">The channel's id (<c>UC…</c>); for a playlist, its owner's, when known.</param>
/// <param name="PlaylistId">The playlist's id; null for a channel.</param>
/// <param name="Title">The channel name or the playlist title.</param>
/// <param name="Kind">A channel or a playlist.</param>
/// <param name="Include">The channel parts polled.</param>
/// <param name="PresetId">The preset of the items it queues.</param>
/// <param name="FolderOverride">The folder of the items it queues; null for the download folder.</param>
/// <param name="IntervalMinutes">Minutes between polls.</param>
/// <param name="Enabled">Whether it polls on its own (Check now works either way).</param>
/// <param name="Backfill">What it did with the videos already there when it was created.</param>
/// <param name="BackfillCount">N for <see cref="WatcherBackfill.LastN"/>.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="LastCheckedAt">When its last poll finished; null before the first.</param>
/// <param name="LastError">Why part of the last poll failed (an <c>error.*</c> code); null when it all worked.</param>
/// <param name="NeedsLogin">The members-only uploads could not be listed: the user is not logged in, or the login does not give access.</param>
/// <param name="NextCheckAt">When it polls next, roughly (polls are staggered); null while disabled.</param>
/// <param name="Transcript">The items it queues also get a transcript (PLAN.md §5.8).</param>
public sealed record WatcherInfo(
    long Id,
    string Url,
    string? ChannelId,
    string? PlaylistId,
    string? Title,
    WatcherKind Kind,
    WatcherIncludes Include,
    string PresetId,
    string? FolderOverride,
    int IntervalMinutes,
    bool Enabled,
    WatcherBackfill Backfill,
    int? BackfillCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastCheckedAt,
    EngineMessage? LastError,
    bool NeedsLogin,
    DateTimeOffset? NextCheckAt,
    bool Transcript = false);

/// <summary>The answer to <c>GET</c> <see cref="ApiRoutes.Watchers"/>, oldest first.</summary>
public sealed record WatcherList(IReadOnlyList<WatcherInfo> Watchers);

/// <summary>
/// The body of <c>POST</c> <see cref="ApiRoutes.Watchers"/>. The engine resolves <see cref="Url"/> first (a channel, a
/// channel tab, or a playlist; not a video), then polls it at once: the videos already there are recorded as seen,
/// except the newest <see cref="BackfillCount"/> with <see cref="WatcherBackfill.LastN"/>.
/// </summary>
/// <param name="Url">A YouTube channel, channel tab or playlist URL.</param>
/// <param name="Include">The channel parts to poll; Videos only by default. At least one for a channel.</param>
/// <param name="PresetId">The preset of the items it queues; the default preset setting by default.</param>
/// <param name="FolderOverride">The folder of the items it queues (absolute, or relative to the download folder).</param>
/// <param name="IntervalMinutes">Minutes between polls (default <see cref="WatcherLimits.DefaultIntervalMinutes"/>, at least <see cref="WatcherLimits.MinIntervalMinutes"/>).</param>
/// <param name="Enabled">Whether it polls on its own; true by default.</param>
/// <param name="Backfill">What to do with the videos already there; <see cref="WatcherBackfill.None"/> by default.</param>
/// <param name="BackfillCount">N for <see cref="WatcherBackfill.LastN"/>, 1 to <see cref="WatcherLimits.MaxBackfillCount"/>.</param>
/// <param name="Transcript">The items it queues also get a transcript; the <c>saveTranscript</c> setting by default.</param>
public sealed record CreateWatcherRequest(
    string? Url,
    WatcherIncludes? Include = null,
    string? PresetId = null,
    string? FolderOverride = null,
    int? IntervalMinutes = null,
    bool? Enabled = null,
    WatcherBackfill? Backfill = null,
    int? BackfillCount = null,
    bool? Transcript = null);

/// <summary>
/// The body of <c>PATCH</c> <see cref="ApiRoutes.Watcher"/>: only the fields that are present (not null) change, all or
/// nothing. An empty <see cref="FolderOverride"/> clears it. A part newly included is not backfilled: the videos already
/// in it are recorded as seen at the next poll.
/// </summary>
public sealed record WatcherPatch(
    WatcherIncludes? Include = null,
    string? PresetId = null,
    string? FolderOverride = null,
    int? IntervalMinutes = null,
    bool? Enabled = null,
    bool? Transcript = null);

/// <summary>Message codes of the watcher endpoints and polls.</summary>
public static class WatcherCodes
{
    /// <summary>404: no such watcher. Args: <c>watcherId</c>.</summary>
    public const string NotFound = "watcher.notFound";

    /// <summary>422: the URL is a video, not a channel or playlist. Args: <c>input</c>.</summary>
    public const string NotChannelOrPlaylist = "watcher.notChannelOrPlaylist";

    /// <summary>409: a watcher of this channel or playlist exists. Args: <c>watcherId</c>.</summary>
    public const string AlreadyWatched = "watcher.alreadyWatched";
}
