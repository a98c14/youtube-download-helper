using System.Text.Json;
using YoutubeDownloadHelper.Core.Runner;

namespace YoutubeDownloadHelper.Core.Transcripts;

/// <summary>A chapter of a video (yt-dlp's <c>chapters</c>).</summary>
public sealed record VideoChapter(TimeSpan Start, string Title);

/// <summary>
/// What a transcript needs from the resolve JSON (<c>yt-dlp -J</c>, PLAN.md §5.8): the video's metadata
/// (<see cref="ResolvedVideo"/>), its page URL, description and chapters for the header, and its caption tracks.
/// </summary>
/// <param name="Video">The metadata the queue already uses.</param>
/// <param name="Url">yt-dlp's <c>webpage_url</c>.</param>
/// <param name="Description">The video description.</param>
/// <param name="Chapters">The chapters, by start time; empty when the video has none.</param>
/// <param name="Captions">The caption tracks, for <see cref="CaptionSelector"/>.</param>
public sealed record TranscriptInfo(
    ResolvedVideo Video,
    string? Url,
    string? Description,
    IReadOnlyList<VideoChapter> Chapters,
    CaptionListing Captions)
{
    /// <summary>Maps yt-dlp's JSON. Returns <see langword="null"/> when it isn't a single video with an id.</summary>
    public static TranscriptInfo? Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            return Parse(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static TranscriptInfo? Parse(JsonElement root)
    {
        if (ResolvedVideo.Parse(root) is not { } video)
        {
            return null;
        }

        return new TranscriptInfo(
            video,
            Text(root, "webpage_url"),
            Text(root, "description"),
            ParseChapters(root),
            CaptionListing.Parse(root));
    }

    private static VideoChapter[] ParseChapters(JsonElement root)
    {
        if (!root.TryGetProperty("chapters", out var chapters) || chapters.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        List<VideoChapter> result = [];
        foreach (var chapter in chapters.EnumerateArray())
        {
            if (chapter.ValueKind == JsonValueKind.Object
                && chapter.TryGetProperty("start_time", out var start)
                && start.ValueKind == JsonValueKind.Number
                && start.TryGetDouble(out var seconds)
                && double.IsFinite(seconds)
                && seconds >= 0
                && seconds < TimeSpan.MaxValue.TotalSeconds)
            {
                result.Add(new VideoChapter(TimeSpan.FromSeconds(seconds), Text(chapter, "title")?.Trim() ?? ""));
            }
        }

        return [.. result.OrderBy(chapter => chapter.Start)];
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;
}
