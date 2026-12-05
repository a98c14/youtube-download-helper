using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Transcripts;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>The icon of the queue table's Transcript column (PLAN.md §5.8, §7.1): one per transcript state.</summary>
public enum TranscriptIcon
{
    /// <summary>No transcript asked for: no icon.</summary>
    None,

    /// <summary>Waits for the download or a free slot.</summary>
    Queued,

    /// <summary>Queued after an error: waits for a retry, a login or a yt-dlp update.</summary>
    Waiting,

    Fetching,
    Ready,
    NotAvailable,
    Failed,
}

/// <summary>What the UI shows and offers for an item's transcript (PLAN.md §5.8).</summary>
public static class TranscriptTexts
{
    public static TranscriptIcon Icon(ItemInfo item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.TranscriptState switch
        {
            TranscriptState.Queued when item.TranscriptError is not null => TranscriptIcon.Waiting,
            TranscriptState.Queued => TranscriptIcon.Queued,
            TranscriptState.Fetching => TranscriptIcon.Fetching,
            TranscriptState.Ready => TranscriptIcon.Ready,
            TranscriptState.NotAvailable => TranscriptIcon.NotAvailable,
            TranscriptState.Failed => TranscriptIcon.Failed,
            _ => TranscriptIcon.None,
        };
    }

    /// <summary>The state in words (the column's tooltip and the details line); null when none was asked for.</summary>
    public static string? Text(LocalizationService localization, ItemInfo item)
    {
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(item);
        return item.TranscriptState switch
        {
            TranscriptState.Queued when item.TranscriptError is { } error =>
                localization.Format(nameof(Strings.Transcript_Waiting), localization.Localize(error)),
            TranscriptState.Queued => localization[nameof(Strings.Transcript_Queued)],
            TranscriptState.Fetching => localization[nameof(Strings.Transcript_Fetching)],
            TranscriptState.Ready => localization[nameof(Strings.Transcript_Ready)],
            TranscriptState.NotAvailable => localization[nameof(Strings.Transcript_NotAvailable)],
            TranscriptState.Failed => item.TranscriptError is { } error
                ? localization.Format(nameof(Strings.Transcript_Failed), localization.Localize(error))
                : localization[nameof(Strings.Transcript_FailedUnknown)],
            _ => null,
        };
    }

    /// <summary>"Get transcript" applies: the item is <c>Completed</c> and its transcript is not being fetched.</summary>
    public static bool CanGet(ItemInfo item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.State == ItemState.Completed && item.TranscriptState != TranscriptState.Fetching;
    }

    /// <summary>The transcript file is there to open.</summary>
    public static bool CanOpen(ItemInfo item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.TranscriptState == TranscriptState.Ready && !string.IsNullOrEmpty(item.TranscriptPath);
    }
}
