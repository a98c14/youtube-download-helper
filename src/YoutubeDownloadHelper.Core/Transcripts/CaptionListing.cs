using System.Text.Json;

namespace YoutubeDownloadHelper.Core.Transcripts;

/// <summary>
/// The caption tracks of a video and its language, from the resolve JSON (<c>yt-dlp -J</c>; spike #114,
/// <c>docs/spikes/transcripts.md</c>). Only tracks with a <c>vtt</c> format are listed, so <c>live_chat</c> is not.
/// </summary>
/// <param name="Language">yt-dlp's <c>language</c> (<c>en</c>, <c>en-US</c>, <c>tr</c>); missing on many older videos.</param>
/// <param name="OriginalAudioLanguage">
/// The <c>language</c> of a format whose <c>language_preference</c> is 10 or more: yt-dlp's mark for the original
/// audio track of a video with dubbed tracks.
/// </param>
/// <param name="Manual">The keys of <c>subtitles</c>, in yt-dlp's order.</param>
/// <param name="Automatic">The keys of <c>automatic_captions</c>, in yt-dlp's order.</param>
public sealed record CaptionListing(
    string? Language,
    string? OriginalAudioLanguage,
    IReadOnlyList<string> Manual,
    IReadOnlyList<string> Automatic)
{
    /// <summary>A video without any caption track.</summary>
    public static CaptionListing Empty { get; } = new(null, null, [], []);

    public static CaptionListing Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return Empty;
        }

        return new CaptionListing(
            NonEmptyText(root, "language"),
            OriginalAudio(root),
            Tracks(root, "subtitles"),
            Tracks(root, "automatic_captions"));
    }

    private static string[] Tracks(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var tracks) || tracks.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        return
        [
            .. tracks.EnumerateObject()
                .Where(track => track.Name.Length > 0 && HasVtt(track.Value))
                .Select(track => track.Name),
        ];
    }

    private static bool HasVtt(JsonElement formats) =>
        formats.ValueKind == JsonValueKind.Array
        && formats.EnumerateArray().Any(format =>
            format.ValueKind == JsonValueKind.Object && string.Equals(NonEmptyText(format, "ext"), "vtt", StringComparison.Ordinal));

    private static string? OriginalAudio(JsonElement root)
    {
        if (!root.TryGetProperty("formats", out var formats) || formats.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var format in formats.EnumerateArray())
        {
            if (format.ValueKind == JsonValueKind.Object
                && format.TryGetProperty("language_preference", out var preference)
                && preference.ValueKind == JsonValueKind.Number
                && preference.TryGetInt32(out var value)
                && value >= 10
                && NonEmptyText(format, "language") is { } language)
            {
                return language;
            }
        }

        return null;
    }

    private static string? NonEmptyText(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;
}
