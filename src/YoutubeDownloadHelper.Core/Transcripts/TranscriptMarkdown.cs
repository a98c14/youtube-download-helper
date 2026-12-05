using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace YoutubeDownloadHelper.Core.Transcripts;

/// <summary>
/// Writes <c>&lt;video name&gt;.transcript.md</c> (PLAN.md §5.8, where the layout is pinned): a header with the
/// video's metadata and caption source, the description, then the text in paragraphs that each start with a
/// <c>[mm:ss]</c> or <c>[h:mm:ss]</c> timestamp, under a <c>##</c> heading per chapter (or one <c>## Transcript</c>).
/// The output uses <c>\n</c> line endings, ends with one newline and does not depend on the current culture.
/// </summary>
public static partial class TranscriptMarkdown
{
    /// <summary>A paragraph ends at the first sentence end after this many characters…</summary>
    public const int SoftParagraphLength = 350;

    /// <summary>…or at the first line after this many, for captions without punctuation.</summary>
    public const int HardParagraphLength = 700;

    public static string Write(TranscriptInfo info, CaptionTrack track, IReadOnlyList<TranscriptLine> lines)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(lines);

        var video = info.Video;
        var text = new StringBuilder();
        text.Append("# ").Append(OneLine(video.Title ?? video.VideoId)).Append("\n\n");
        Field(text, "Channel", video.Channel);
        Field(text, "URL", info.Url);
        Field(text, "Uploaded", video.UploadDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Field(text, "Duration", video.Duration is { } duration ? FormatTime(duration) : null);
        Field(text, "Captions", (track.Kind == CaptionKind.Manual ? "manual" : "automatic (speech recognition)") + ", " + track.Language);
        text.Append('\n');

        if (!string.IsNullOrWhiteSpace(info.Description))
        {
            text.Append("## Description\n\n").Append(EscapeBlock(info.Description)).Append("\n\n");
        }

        foreach (var (heading, sectionLines) in Sections(info.Chapters, lines))
        {
            text.Append("## ").Append(heading).Append("\n\n");
            foreach (var (start, paragraph) in Paragraphs(sectionLines))
            {
                text.Append('[').Append(FormatTime(start)).Append("] ").Append(paragraph).Append("\n\n");
            }
        }

        return text.ToString().TrimEnd('\n') + "\n";
    }

    /// <summary><c>mm:ss</c> under an hour, <c>h:mm:ss</c> from one hour on; seconds are truncated.</summary>
    public static string FormatTime(TimeSpan time)
    {
        var seconds = Math.Max(0, (long)time.TotalSeconds);
        return seconds < 3600
            ? string.Create(CultureInfo.InvariantCulture, $"{seconds / 60:00}:{seconds % 60:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}");
    }

    private static void Field(StringBuilder text, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            text.Append("- **").Append(name).Append(":** ").Append(OneLine(value)).Append('\n');
        }
    }

    // One section per chapter, in order, empty ones included so the outline stays whole; a line belongs to the last
    // chapter that starts at or before it (lines before the first chapter go to the first).
    private static List<(string Heading, List<TranscriptLine> Lines)> Sections(
        IReadOnlyList<VideoChapter> chapters, IReadOnlyList<TranscriptLine> lines)
    {
        if (chapters.Count == 0)
        {
            return [("Transcript", [.. lines])];
        }

        var sections = chapters
            .Select(chapter => (Heading: chapter.Title.Length > 0 ? OneLine(chapter.Title) : FormatTime(chapter.Start), Lines: new List<TranscriptLine>()))
            .ToList();
        foreach (var line in lines)
        {
            var index = 0;
            while (index + 1 < chapters.Count && chapters[index + 1].Start <= line.Start)
            {
                index++;
            }

            sections[index].Lines.Add(line);
        }

        return sections;
    }

    // Lines joined into paragraphs. A paragraph ends at a sentence end after SoftParagraphLength characters, at any
    // line after HardParagraphLength, and before a speaker change (">>" in broadcast captions; the marker is dropped).
    private static List<(TimeSpan Start, string Text)> Paragraphs(List<TranscriptLine> lines)
    {
        List<(TimeSpan Start, string Text)> paragraphs = [];
        StringBuilder? current = null;
        var currentStart = TimeSpan.Zero;
        var breakBefore = false;
        foreach (var line in lines)
        {
            var text = line.Text;
            if (SpeakerChange().Match(text) is { Success: true } marker)
            {
                text = text[marker.Length..];
                breakBefore = true;
            }

            if (text.Length == 0)
            {
                continue;
            }

            if (current is null
                || breakBefore
                || current.Length >= HardParagraphLength
                || (current.Length >= SoftParagraphLength && EndsSentence(current)))
            {
                Flush();
                current = new StringBuilder(text);
                currentStart = line.Start;
                breakBefore = false;
            }
            else
            {
                current.Append(' ').Append(text);
            }
        }

        Flush();
        return paragraphs;

        void Flush()
        {
            if (current is { Length: > 0 })
            {
                paragraphs.Add((currentStart, current.ToString()));
            }

            current = null;
        }
    }

    private static bool EndsSentence(StringBuilder text)
    {
        var end = text.Length - 1;
        while (end >= 0 && "\"'”’»)]".Contains(text[end], StringComparison.Ordinal))
        {
            end--;
        }

        return end >= 0 && ".?!…".Contains(text[end], StringComparison.Ordinal);
    }

    private static string OneLine(string text) => Whitespace().Replace(text, " ").Trim();

    // The description as written, except that a line Markdown would read as a heading or a heading underline is
    // escaped, so it can't break the transcript's own outline.
    private static string EscapeBlock(string text) =>
        string.Join('\n', text.ReplaceLineEndings("\n").TrimEnd().Split('\n').Select(line =>
            HeadingLike().IsMatch(line) ? "\\" + line.TrimStart() : line.TrimEnd()));

    [GeneratedRegex(@"^>{2,}\s*", RegexOptions.CultureInvariant)]
    private static partial Regex SpeakerChange();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^ {0,3}(#{1,6}(\s|$)|=+\s*$|-{2,}\s*$)", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingLike();
}
