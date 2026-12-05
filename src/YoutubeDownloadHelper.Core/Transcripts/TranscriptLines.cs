namespace YoutubeDownloadHelper.Core.Transcripts;

/// <summary>A line of spoken text and when it starts.</summary>
public sealed record TranscriptLine(TimeSpan Start, string Text);

/// <summary>
/// Turns caption cues into the text that was said, each line once (PLAN.md §5.8; rule from spike #114).
/// </summary>
public static class TranscriptLines
{
    /// <summary>
    /// The lines of <paramref name="document"/>, in order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Rolling captions</b> (<see cref="VttDocument.IsRolling"/>): a cue shows the previous line again as its first
    /// line, and a 10 ms cue after each one repeats the finished line above a blank one. So a cue's first line is
    /// dropped when it is not blank and equals the last line taken; its other non-blank lines are new. On the spike's
    /// samples (four tracks, 17,700 cues) every repeated first line matched, and no other line repeated. A line that
    /// is really said twice survives, because only the first line of a cue is compared.
    /// </para>
    /// <para>
    /// <b>Other captions:</b> one line per cue, its lines joined with a space. Nothing is removed: a manual track
    /// repeats a line only when it is said again.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<TranscriptLine> From(VttDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        List<TranscriptLine> result = [];
        if (!document.IsRolling)
        {
            foreach (var cue in document.Cues)
            {
                var text = string.Join(' ', cue.Lines.Where(line => line.Length > 0));
                if (text.Length > 0)
                {
                    result.Add(new TranscriptLine(cue.Start, text));
                }
            }

            return result;
        }

        string? previous = null;
        foreach (var cue in document.Cues)
        {
            var first = cue.Lines.Count > 0 && cue.Lines[0].Length > 0 && string.Equals(cue.Lines[0], previous, StringComparison.Ordinal)
                ? 1
                : 0;
            foreach (var line in cue.Lines.Skip(first).Where(line => line.Length > 0))
            {
                result.Add(new TranscriptLine(cue.Start, line));
                previous = line;
            }
        }

        return result;
    }
}
