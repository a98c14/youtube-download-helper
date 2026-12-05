using System.Text.RegularExpressions;

namespace YoutubeDownloadHelper.Core.Transcripts;

/// <summary>Where a caption track comes from (PLAN.md §5.8).</summary>
public enum CaptionKind
{
    /// <summary>Uploaded by the creator (yt-dlp's <c>subtitles</c>, <c>--write-subs</c>).</summary>
    Manual,

    /// <summary>YouTube's speech recognition (yt-dlp's <c>automatic_captions</c>, <c>--write-auto-subs</c>).</summary>
    Automatic,
}

/// <summary>
/// The caption track a transcript is made from, chosen by <see cref="CaptionSelector"/> (PLAN.md §5.8).
/// </summary>
/// <param name="Key">
/// yt-dlp's key for the track, exactly as in the resolve JSON (<c>en</c>, <c>tr-KZrcWfPZoKc</c>, <c>en-orig</c>); the
/// caption file is <c>captions.&lt;Key&gt;.vtt</c> (<see cref="TranscriptFiles.CaptionPath"/>).
/// </param>
/// <param name="Kind">Manual or automatic.</param>
/// <param name="Language">The track's language tag (<c>en</c>, <c>tr</c>, <c>en-US</c>), for the transcript header.</param>
public sealed record CaptionTrack(string Key, CaptionKind Kind, string Language)
{
    /// <summary>
    /// The <c>--sub-langs</c> value that selects exactly this track: yt-dlp reads it as a regular expression that must
    /// match the whole key, so the key is escaped.
    /// </summary>
    public string SubLangsPattern => Regex.Escape(Key);

    /// <summary><c>--write-subs</c> for a manual track, <c>--write-auto-subs</c> for an automatic one.</summary>
    public string WriteOption => Kind == CaptionKind.Manual ? "--write-subs" : "--write-auto-subs";
}
