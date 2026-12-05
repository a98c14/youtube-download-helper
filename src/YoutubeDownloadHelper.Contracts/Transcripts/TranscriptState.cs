namespace YoutubeDownloadHelper.Contracts.Transcripts;

/// <summary>
/// Where an item's transcript is (PLAN.md §5.8). Independent of the item's own state: a transcript is fetched for a
/// <c>Completed</c> item, which stays <c>Completed</c> whatever happens to it.
/// </summary>
public enum TranscriptState
{
    /// <summary>Not asked for.</summary>
    None,

    /// <summary>
    /// Asked for: waits for the download to complete, for a free slot, or (with an error set) for a retry, a login or a
    /// yt-dlp update.
    /// </summary>
    Queued,

    /// <summary>The caption job is running.</summary>
    Fetching,

    /// <summary>Written; the path is in the item's <c>transcriptPath</c>.</summary>
    Ready,

    /// <summary>The video has no caption track in its own language (not an error).</summary>
    NotAvailable,

    /// <summary>The caption job failed; the item's <c>transcriptError</c> says why.</summary>
    Failed,
}
