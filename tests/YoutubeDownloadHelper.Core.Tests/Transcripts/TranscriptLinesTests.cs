using YoutubeDownloadHelper.Core.Transcripts;
using YoutubeDownloadHelper.Tests.Shared;

namespace YoutubeDownloadHelper.Core.Tests.Transcripts;

public sealed class TranscriptLinesTests
{
    [Theory]
    [InlineData("artemis-acceleration.en-orig.vtt")]
    [InlineData("artemis-acceleration.en-cc1.vtt")]
    [InlineData("apple-duo.tr-orig.vtt")]
    public void Rolling_captions_give_each_line_once(string fixture)
    {
        var document = TranscriptFixtures.Vtt(fixture);

        var lines = TranscriptLines.From(document);

        // On YouTube's rolling tracks each cue either adds one line under the repeated previous one, or only repeats
        // the finished line above a blank one: one line per cue that does not end blank.
        Assert.Equal(document.Cues.Count(cue => cue.Lines[^1].Length > 0), lines.Count);
        Approval.Verify(Render(lines), Path.Combine("Transcripts", "Snapshots"), Path.GetFileNameWithoutExtension(fixture) + ".lines");
    }

    [Fact]
    public void The_spoken_text_of_a_rolling_track_reads_once()
    {
        var lines = TranscriptLines.From(TranscriptFixtures.Vtt("apple-duo.tr-orig.vtt"));

        var text = string.Join(' ', lines.Select(line => line.Text));
        Assert.StartsWith(
            "D U O. D U O. Bu iPhone Duo. Apple'ın ilk katlanabilir telefonu. Duo isminin bu şekilden geldiğini pek sanmıyorum ama",
            text,
            StringComparison.Ordinal);
        Assert.Single(lines, line => line.Text.StartsWith("ilk katlanabilir", StringComparison.Ordinal));
    }

    [Fact]
    public void A_line_said_twice_in_a_rolling_track_is_kept()
    {
        // The blank lines of rolling cues hold one space.
        var document = VttParser.Parse(
            "WEBVTT\n\n"
            + "00:00:01.000 --> 00:00:02.000\n \nnever<00:00:01.500><c> gonna</c>\n\n"
            + "00:00:02.000 --> 00:00:02.010\nnever gonna\n \n\n"
            + "00:00:02.010 --> 00:00:03.000\nnever gonna\nnever<00:00:02.500><c> gonna</c>\n\n"
            + "00:00:03.000 --> 00:00:03.010\nnever gonna\n \n");

        var lines = TranscriptLines.From(document);

        Assert.Equal(
            [new TranscriptLine(TimeSpan.FromSeconds(1), "never gonna"), new TranscriptLine(TimeSpan.FromMilliseconds(2010), "never gonna")],
            lines);
    }

    [Fact]
    public void Manual_captions_keep_every_cue_and_join_its_lines()
    {
        var lines = TranscriptLines.From(TranscriptFixtures.Vtt("apple-duo.tr-manual.vtt"));

        // The video really says "D. U. O." twice.
        Assert.Equal("D. U. O.", lines[0].Text);
        Assert.Equal("D. U. O.", lines[1].Text);
        Assert.Contains(lines, line => line.Text == "Duo isminin bu şekilden geldiğini pek sanmıyorum ama");
    }

    private static string Render(IReadOnlyList<TranscriptLine> lines) =>
        string.Concat(lines.Select(line => TranscriptMarkdown.FormatTime(line.Start) + " " + line.Text + "\n"));
}
