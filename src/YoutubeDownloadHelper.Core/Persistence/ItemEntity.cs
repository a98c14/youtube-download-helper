using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Transcripts;
using YoutubeDownloadHelper.Core.Transcripts;

namespace YoutubeDownloadHelper.Core.Persistence;

/// <summary>
/// A queue item, active or in history, or a video a watcher has seen (table <c>items</c>, PLAN.md §8). Mutated only by
/// the queue actor. <see cref="Entity.Id"/> also names the item's work folder (<see cref="DataPaths.WorkDirFor"/>);
/// <see cref="Entity.UpdatedAt"/> is the history sort key.
/// </summary>
public sealed class ItemEntity : Entity
{
    public required string Url { get; set; }

    /// <summary>yt-dlp's extractor key, lowercase (e.g. <c>youtube</c>); with <see cref="VideoId"/> it identifies the video (<see cref="ItemQueries.GetDownloadedVideoIdsAsync"/>).</summary>
    public string? Extractor { get; set; }

    public string? VideoId { get; set; }

    public string? Title { get; set; }

    public string? Channel { get; set; }

    public string? ChannelId { get; set; }

    public DateOnly? UploadDate { get; set; }

    public double? DurationSeconds { get; set; }

    /// <summary>yt-dlp's <c>availability</c> (<c>public</c>, <c>subscriber_only</c>, …).</summary>
    public string? Availability { get; set; }

    /// <summary>yt-dlp's <c>live_status</c>; shown as a badge only in v1.</summary>
    public string? LiveStatus { get; set; }

    public required string PresetId { get; set; }

    /// <summary>The destination folder, or null for the download folder setting.</summary>
    public string? Folder { get; set; }

    /// <summary>Download even when this video was downloaded before.</summary>
    public bool Force { get; set; }

    public ItemState State { get; set; }

    /// <summary>Queue order; unique and contiguous among active items (kept by the queue actor).</summary>
    public long Position { get; set; }

    /// <summary>The retry count the backoff uses (PLAN.md §5.2); a manual retry resets it.</summary>
    public int Attempt { get; set; }

    /// <summary>
    /// When a <see cref="ItemState.WaitingRetry"/> item is retried, or when a <see cref="ItemState.WaitingToolFix"/> item
    /// fails if no yt-dlp update came (PLAN.md §5.2).
    /// </summary>
    public DateTimeOffset? NextAttemptAt { get; set; }

    /// <summary>The <see cref="Contracts.Errors.ErrorCategory"/> name.</summary>
    public string? ErrorCategory { get; set; }

    /// <summary>Stable message code, e.g. <c>error.unavailable.private</c>.</summary>
    public string? ErrorCode { get; set; }

    /// <summary>The message args as a JSON object.</summary>
    public string? ErrorArgsJson { get; set; }

    /// <summary>English fallback message.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// The downloaded file. Set when the item enters <see cref="ItemState.Completed"/>; cleared when it enters
    /// <see cref="ItemState.Removed"/>, whether or not the file itself was deleted.
    /// </summary>
    public string? FilePath { get; set; }

    /// <summary>The size estimate while resolving or downloading, then the final size.</summary>
    public long? SizeBytes { get; set; }

    /// <summary>When the item entered <see cref="ItemState.Removed"/>.</summary>
    public DateTimeOffset? RemovedAt { get; set; }

    public long? WatcherId { get; set; }

    /// <summary>A transcript was asked for with the download: it is queued when the item completes (PLAN.md §5.8).</summary>
    public bool Transcript { get; set; }

    /// <summary>Where the transcript is; independent of <see cref="State"/> (PLAN.md §5.8).</summary>
    public TranscriptState TranscriptState { get; set; }

    /// <summary>The transcript file, while <see cref="Contracts.Transcripts.TranscriptState.Ready"/>.</summary>
    public string? TranscriptPath { get; set; }

    /// <summary>When the transcript was last queued: transcript jobs run oldest first.</summary>
    public DateTimeOffset? TranscriptQueuedAt { get; set; }

    /// <summary>The transcript job's own retry count (the backoff, PLAN.md §5.2); a new request resets it.</summary>
    public int TranscriptAttempt { get; set; }

    /// <summary>What a queued transcript job waits for after a failure.</summary>
    public TranscriptWait TranscriptWait { get; set; }

    /// <summary>The retry time (<see cref="TranscriptWait.Retry"/>) or the tool-fix deadline (<see cref="TranscriptWait.ToolFix"/>).</summary>
    public DateTimeOffset? TranscriptNextAttemptAt { get; set; }

    /// <summary>The transcript job's last error: its <see cref="Contracts.Errors.ErrorCategory"/> name.</summary>
    public string? TranscriptErrorCategory { get; set; }

    /// <summary>Stable message code of the transcript job's last error.</summary>
    public string? TranscriptErrorCode { get; set; }

    /// <summary>The message args as a JSON object.</summary>
    public string? TranscriptErrorArgsJson { get; set; }

    /// <summary>English fallback message.</summary>
    public string? TranscriptErrorMessage { get; set; }

    /// <summary>Single account in v1; kept for a later multi-account migration (PLAN.md §2).</summary>
    public string AccountId { get; set; } = Accounts.Default;

    public WatcherEntity? Watcher { get; set; }

    public List<ItemEventEntity> Events { get; } = [];
}
