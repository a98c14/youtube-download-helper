namespace YoutubeDownloadHelper.Contracts.Transcripts;

/// <summary>
/// The body of <c>POST</c> <see cref="ApiRoutes.ItemsTranscript"/>: fetch a transcript for each of these
/// <c>Completed</c> items, again if they have one. All or nothing: one unknown id is <c>404</c>
/// <c>queue.itemNotFound</c>, one item that is not <c>Completed</c> is <c>409</c> <c>queue.invalidTransition</c>.
/// Answers <c>202</c> when a transcript job was queued, <c>204</c> when there was nothing to do (an empty list, or every
/// item's transcript is already being fetched), <c>400</c> <c>api.invalidParameter</c> when <c>ids</c> is missing.
/// </summary>
/// <param name="Ids">The item ids.</param>
public sealed record TranscriptRequest(IReadOnlyList<long> Ids);

/// <summary>Message codes of transcript errors that are not yt-dlp errors (those use <c>ErrorCodes</c>).</summary>
public static class TranscriptCodes
{
    /// <summary>
    /// The transcript could not be written next to the video (or the caption file could not be read). Args: <c>path</c>,
    /// <c>reason</c> (the system's message, in the engine's language).
    /// </summary>
    public const string WriteFailed = "transcript.writeFailed";

    /// <summary>The item has no downloaded file to put the transcript next to. Args: <c>itemId</c>.</summary>
    public const string NoFile = "transcript.noFile";
}
