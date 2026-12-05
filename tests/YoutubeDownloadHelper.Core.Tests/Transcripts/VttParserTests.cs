using YoutubeDownloadHelper.Core.Transcripts;

namespace YoutubeDownloadHelper.Core.Tests.Transcripts;

public sealed class VttParserTests
{
    [Fact]
    public void Cues_are_read_with_their_timing_and_header_and_notes_are_skipped()
    {
        var document = TranscriptFixtures.Vtt("me-at-the-zoo.en.vtt");

        Assert.False(document.IsRolling);
        Assert.Equal(6, document.Cues.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(1200), document.Cues[0].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(3360), document.Cues[0].End);
        Assert.Equal(["All right, so here we are, in front of the", "elephants"], document.Cues[0].Lines);
        Assert.Equal(TimeSpan.FromMilliseconds(16_881), document.Cues[^1].Start);
    }

    [Fact]
    public void Tags_are_stripped_and_entities_decoded()
    {
        var document = VttParser.Parse("""
            WEBVTT

            1
            00:01:23.316 --> 00:01:25.051 align:start position:0%
            &gt;&gt;<00:01:23.349><c> F</c><00:01:23.382><c>or</c><00:01:23.416><c> o</c><00:01:23.449><c>ve</c><00:01:23.482><c>r</c>
            <v Roger>Tom &amp; Jerry&nbsp;&#39;s</v> <c.colorE5E5E5>  café  </c>

            01:25.051 --> 01:26.000
            &lt;b&gt; stays text
            """);

        Assert.True(document.IsRolling);
        Assert.Equal(2, document.Cues.Count);
        Assert.Equal([">> For over", "Tom & Jerry 's café"], document.Cues[0].Lines);
        Assert.Equal(new TimeSpan(0, 0, 1, 25, 51), document.Cues[1].Start);
        Assert.Equal(["<b> stays text"], document.Cues[1].Lines);
    }

    [Fact]
    public void A_line_with_only_spaces_stays_in_its_cue_as_an_empty_line()
    {
        var document = VttParser.Parse("WEBVTT\r\n\r\n00:00:21.790 --> 00:00:21.800 align:start position:0%\r\nWe're no strangers to\r\n \r\n\r\n00:00:22.000 --> 00:00:23.000\r\nnext\r\n");

        Assert.Equal(["We're no strangers to", ""], document.Cues[0].Lines);
        Assert.Equal(["next"], document.Cues[1].Lines);
    }

    [Theory]
    [InlineData("00:00:01.000 -> 00:00:02.000")]
    [InlineData("00:00:aa.000 --> 00:00:02.000")]
    [InlineData("1:2:3:4.000 --> 00:00:02.000")]
    public void A_cue_with_an_unreadable_timing_is_skipped(string timing)
    {
        var document = VttParser.Parse($"WEBVTT\n\n{timing}\nlost\n\n00:00:03.000 --> 00:00:04.000\nkept\n");

        Assert.Equal(["kept"], Assert.Single(document.Cues).Lines);
    }

    [Theory]
    [InlineData("artemis-acceleration.en-orig.vtt", true)]
    [InlineData("artemis-acceleration.en-cc1.vtt", true)]
    [InlineData("apple-duo.tr-orig.vtt", true)]
    [InlineData("apple-duo.tr-manual.vtt", false)]
    [InlineData("me-at-the-zoo.en.vtt", false)]
    public void Rolling_tracks_are_recognized_by_their_word_timestamps(string fixture, bool rolling)
    {
        var document = TranscriptFixtures.Vtt(fixture);

        Assert.Equal(rolling, document.IsRolling);
        Assert.NotEmpty(document.Cues);
        Assert.All(document.Cues, cue => Assert.All(cue.Lines, line => Assert.DoesNotContain('<', line)));
    }

    [Fact]
    public void Times_past_one_hour_are_read()
    {
        var document = TranscriptFixtures.Vtt("artemis-acceleration.en-orig.vtt");

        Assert.Contains(document.Cues, cue => cue.Start >= TimeSpan.FromHours(1));
    }
}
