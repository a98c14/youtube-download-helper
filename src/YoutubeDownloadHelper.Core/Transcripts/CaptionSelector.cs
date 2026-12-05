namespace YoutubeDownloadHelper.Core.Transcripts;

/// <summary>
/// Picks the one caption track a transcript is made from (PLAN.md §5.8; spike #114): the video's original language,
/// a manual track over the automatic one, never an auto-translation and never more than one track.
/// </summary>
public static class CaptionSelector
{
    /// <summary>The suffix yt-dlp gives YouTube's untranslated speech-recognition track (<c>en-orig</c>).</summary>
    public const string OriginalSuffix = "-orig";

    /// <summary>
    /// The track to download, or <see langword="null"/> when the video has none in its original language (transcript
    /// state <c>NotAvailable</c>).
    /// </summary>
    /// <remarks>
    /// The original language is <see cref="CaptionListing.Language"/>, else the original audio track's, else the
    /// language of the only <c>-orig</c> track, else that of the first manual track. Automatic tracks are taken only
    /// with the <c>-orig</c> suffix: every other key of <c>automatic_captions</c> is a translation (or, when no
    /// <c>-orig</c> exists, an HLS copy of a manual track).
    /// </remarks>
    public static CaptionTrack? Select(CaptionListing captions)
    {
        ArgumentNullException.ThrowIfNull(captions);

        var originals = captions.Automatic.Where(key => key.EndsWith(OriginalSuffix, StringComparison.Ordinal)).ToList();
        var language = captions.Language
            ?? captions.OriginalAudioLanguage
            ?? (originals.Count == 1 ? LanguageOf(originals[0]) : null)
            ?? (captions.Manual.Count > 0 ? LanguageOf(captions.Manual[0]) : null);
        if (language is null)
        {
            return null;
        }

        if (Best(captions.Manual, language) is { } manual)
        {
            return new CaptionTrack(manual, CaptionKind.Manual, LanguageOf(manual));
        }

        return Best(originals, language) is { } automatic
            ? new CaptionTrack(automatic, CaptionKind.Automatic, LanguageOf(automatic))
            : null;
    }

    /// <summary>
    /// The language tag of a track key: without <c>-orig</c> and without the track id YouTube appends to named tracks
    /// (<c>tr-KZrcWfPZoKc</c> → <c>tr</c>, <c>en-US-orig</c> → <c>en-US</c>, <c>es-419</c> stays).
    /// </summary>
    public static string LanguageOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (key.EndsWith(OriginalSuffix, StringComparison.Ordinal))
        {
            key = key[..^OriginalSuffix.Length];
        }

        var parts = key.Split('-');
        var kept = 1;
        while (kept < parts.Length && IsRegionOrScript(parts[kept]))
        {
            kept++;
        }

        return string.Join('-', parts, 0, kept);
    }

    // The first key in the exact language, else the first in the same primary language (en-US matches en).
    private static string? Best(IReadOnlyList<string> keys, string language) =>
        keys.FirstOrDefault(key => string.Equals(LanguageOf(key), language, StringComparison.OrdinalIgnoreCase))
        ?? keys.FirstOrDefault(key => string.Equals(Primary(LanguageOf(key)), Primary(language), StringComparison.OrdinalIgnoreCase));

    private static string Primary(string tag) => tag.Split('-')[0];

    // BCP 47 region (DE, 419) or script (Hans) subtags; YouTube's track ids are longer or mixed.
    private static bool IsRegionOrScript(string part) =>
        part.Length switch
        {
            2 or 4 => part.All(char.IsAsciiLetter),
            3 => part.All(char.IsAsciiDigit),
            _ => false,
        };
}
