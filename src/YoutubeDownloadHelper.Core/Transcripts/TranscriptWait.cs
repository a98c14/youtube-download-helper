namespace YoutubeDownloadHelper.Core.Transcripts;

/// <summary>
/// What a <see cref="Contracts.Transcripts.TranscriptState.Queued"/> transcript job waits for after a failure (PLAN.md
/// §5.2, §5.8): the transcript counterpart of <c>WaitingRetry</c>, <c>WaitingAuth</c> and <c>WaitingToolFix</c>, which
/// the item itself cannot enter because it stays <c>Completed</c>.
/// </summary>
public enum TranscriptWait
{
    /// <summary>Nothing: it runs when a slot is free.</summary>
    None,

    /// <summary>The backoff after a transient error; until the item's <c>TranscriptNextAttemptAt</c>.</summary>
    Retry,

    /// <summary>A login (released with the items waiting for auth).</summary>
    Auth,

    /// <summary>A yt-dlp update (released with the items waiting for one); fails at <c>TranscriptNextAttemptAt</c>.</summary>
    ToolFix,
}
