using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace YoutubeDownloadHelper.Core.Transcripts;

/// <summary>A WebVTT cue: its timing and its text lines, cleaned (tags stripped, entities decoded, spaces collapsed).</summary>
/// <param name="Start">When the cue starts.</param>
/// <param name="End">When the cue ends.</param>
/// <param name="Lines">The payload lines in order; a line with only spaces stays as an empty string.</param>
public sealed record VttCue(TimeSpan Start, TimeSpan End, IReadOnlyList<string> Lines);

/// <summary>A parsed WebVTT file.</summary>
/// <param name="Cues">The cues in file order.</param>
/// <param name="IsRolling">
/// Whether any cue has inline word timestamps (<c>&lt;00:00:19.039&gt;&lt;c&gt; no&lt;/c&gt;</c>): YouTube's
/// "rolling" format, where each line is shown again at the top of the next cue (spike #114). Automatic tracks are
/// always rolling; broadcast manual tracks (<c>CC1</c>) can be too.
/// </param>
public sealed record VttDocument(IReadOnlyList<VttCue> Cues, bool IsRolling);

/// <summary>
/// Reads the WebVTT files yt-dlp writes for YouTube captions (PLAN.md §5.8). Header, <c>NOTE</c>, <c>STYLE</c> and
/// <c>REGION</c> blocks are skipped, and so is a cue whose timing line can't be read. Culture-independent.
/// </summary>
public static partial class VttParser
{
    public static VttDocument Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var lines = text.TrimStart('﻿').ReplaceLineEndings("\n").Split('\n');
        List<VttCue> cues = [];
        var rolling = false;
        var index = 0;
        while (index < lines.Length)
        {
            // A block runs to the next empty line. A line with only spaces is part of the block: rolling cues use one
            // as their blank second line.
            var start = index;
            while (index < lines.Length && lines[index].Length > 0)
            {
                index++;
            }

            var block = lines.AsSpan(start, index - start);
            index++;
            if (block.IsEmpty)
            {
                continue;
            }

            var timing = block[0].Contains("-->", StringComparison.Ordinal) ? 0
                : block.Length > 1 && block[1].Contains("-->", StringComparison.Ordinal) ? 1
                : -1;
            if (timing < 0 || !TryParseTiming(block[timing], out var cueStart, out var cueEnd))
            {
                continue;
            }

            List<string> payload = [];
            foreach (var line in block[(timing + 1)..])
            {
                rolling |= InlineTimestamp().IsMatch(line);
                payload.Add(Clean(line));
            }

            cues.Add(new VttCue(cueStart, cueEnd, payload));
        }

        return new VttDocument(cues, rolling);
    }

    /// <summary>Strips tags, decodes HTML entities and collapses white space.</summary>
    public static string Clean(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        var text = WebUtility.HtmlDecode(Tag().Replace(line, ""));
        return Spaces().Replace(text, " ").Trim();
    }

    private static bool TryParseTiming(string line, out TimeSpan start, out TimeSpan end)
    {
        start = end = default;
        var match = Timing().Match(line);
        return match.Success
            && TryParseTime(match.Groups["start"].Value, out start)
            && TryParseTime(match.Groups["end"].Value, out end);
    }

    // hh:mm:ss.ttt or mm:ss.ttt (WebVTT allows the hours to be left out).
    private static bool TryParseTime(string value, out TimeSpan time)
    {
        time = default;
        var parts = value.Split(':');
        if (parts.Length is < 2 or > 3)
        {
            return false;
        }

        var hours = 0;
        if (parts.Length == 3 && !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hours))
        {
            return false;
        }

        if (!int.TryParse(parts[^2], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            || !decimal.TryParse(parts[^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds))
        {
            return false;
        }

        time = TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(minutes) + TimeSpan.FromMilliseconds((double)Math.Round(seconds * 1000));
        return true;
    }

    [GeneratedRegex(@"^\s*(?<start>[0-9:.]+)\s+-->\s+(?<end>[0-9:.]+)", RegexOptions.CultureInvariant)]
    private static partial Regex Timing();

    [GeneratedRegex(@"<(?:\d+:)?\d{2}:\d{2}\.\d{3}>", RegexOptions.CultureInvariant)]
    private static partial Regex InlineTimestamp();

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex Tag();

    // \s includes the no-break space (&nbsp;).
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}
