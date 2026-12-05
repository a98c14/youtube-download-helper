using System.Globalization;
using YoutubeDownloadHelper.Core.Runner;
using YoutubeDownloadHelper.Core.Transcripts;
using YoutubeDownloadHelper.Tests.Shared;

namespace YoutubeDownloadHelper.Core.Tests.Transcripts;

public sealed class TranscriptMarkdownTests
{
    private static readonly string SnapshotDir = Path.Combine("Transcripts", "Snapshots");

    [Theory]
    // Manual English captions, three chapters.
    [InlineData("me-at-the-zoo", "me-at-the-zoo.en.vtt", "en")]
    // Turkish automatic captions (non-ASCII title, channel and text), seven chapters; the fixture covers the first.
    [InlineData("apple-duo", "apple-duo.tr-orig.vtt", "tr-orig")]
    // Turkish manual captions.
    [InlineData("apple-duo", "apple-duo.tr-manual.vtt", "tr-KZrcWfPZoKc")]
    // No chapters, a two-hour video: [h:mm:ss] from one hour on.
    [InlineData("artemis-acceleration", "artemis-acceleration.en-orig.vtt", "en-orig")]
    // Rolling manual (broadcast) captions with ">>" speaker changes.
    [InlineData("artemis-acceleration", "artemis-acceleration.en-cc1.vtt", "en-uYU-mmqFLq8")]
    public void Transcripts_are_written_in_the_pinned_layout(string info, string vtt, string key)
    {
        var track = new CaptionTrack(
            key,
            key.EndsWith("-orig", StringComparison.Ordinal) ? CaptionKind.Automatic : CaptionKind.Manual,
            CaptionSelector.LanguageOf(key));

        var markdown = Write(info, vtt, track);

        Approval.Verify(markdown, SnapshotDir, Path.GetFileNameWithoutExtension(vtt), "md");
    }

    [Fact]
    public void The_output_does_not_depend_on_the_culture()
    {
        var track = new CaptionTrack("en-orig", CaptionKind.Automatic, "en");
        var invariant = Write("artemis-acceleration", "artemis-acceleration.en-orig.vtt", track);

        var original = CultureInfo.CurrentCulture;
        try
        {
            foreach (var culture in new[] { "tr-TR", "ar-SA", "de-DE" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                Assert.Equal(invariant, Write("artemis-acceleration", "artemis-acceleration.en-orig.vtt", track));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Theory]
    [InlineData(0, "00:00")]
    [InlineData(59.999, "00:59")]
    [InlineData(61, "01:01")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "1:00:00")]
    [InlineData(36_061, "10:01:01")]
    [InlineData(-5, "00:00")]
    public void Timestamps_are_mm_ss_under_an_hour_and_h_mm_ss_from_one_hour(double seconds, string expected) =>
        Assert.Equal(expected, TranscriptMarkdown.FormatTime(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Paragraphs_break_at_a_sentence_end_after_the_soft_length_or_at_the_hard_length()
    {
        var sentence = new string('a', TranscriptMarkdown.SoftParagraphLength) + ".";
        var unpunctuated = new string('b', TranscriptMarkdown.HardParagraphLength);
        var markdown = TranscriptMarkdown.Write(
            Info(),
            new CaptionTrack("en-orig", CaptionKind.Automatic, "en"),
            [
                new(TimeSpan.FromSeconds(1), "short."),
                new(TimeSpan.FromSeconds(2), sentence),
                new(TimeSpan.FromSeconds(3), "next"),
                new(TimeSpan.FromSeconds(4), unpunctuated),
                new(TimeSpan.FromSeconds(5), "after the hard limit"),
                new(TimeSpan.FromSeconds(6), ">> new speaker"),
                new(TimeSpan.FromSeconds(7), ">>"),
                new(TimeSpan.FromSeconds(8), "another one"),
            ]);

        var body = markdown[(markdown.IndexOf("## Transcript\n\n", StringComparison.Ordinal) + 15)..];
        Assert.Equal(
            $"[00:01] short. {sentence}\n\n[00:03] next {unpunctuated}\n\n[00:05] after the hard limit\n\n[00:06] new speaker\n\n[00:08] another one\n",
            body);
    }

    [Fact]
    public void Description_lines_that_read_as_headings_are_escaped()
    {
        var info = Info() with { Description = "Intro\n# Not a heading\n  ## nor this\n#hashtag stays\nUnderlined\n===\n---\n- a list item" };

        var markdown = TranscriptMarkdown.Write(info, new CaptionTrack("en", CaptionKind.Manual, "en"), []);

        Assert.Contains(
            "## Description\n\nIntro\n\\# Not a heading\n\\## nor this\n#hashtag stays\nUnderlined\n\\===\n\\---\n- a list item\n\n## Transcript\n",
            markdown,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_metadata_is_left_out()
    {
        var info = new TranscriptInfo(
            new ResolvedVideo("youtube", "abc", null, null, null, null, null, null, null, null, null), null, null, [], CaptionListing.Empty);

        var markdown = TranscriptMarkdown.Write(info, new CaptionTrack("tr", CaptionKind.Manual, "tr"), [new(TimeSpan.Zero, "Merhaba")]);

        Assert.Equal("# abc\n\n- **Captions:** manual, tr\n\n## Transcript\n\n[00:00] Merhaba\n", markdown);
    }

    [Fact]
    public void Lines_before_the_first_chapter_go_to_it_and_empty_chapters_keep_their_heading()
    {
        var info = Info() with { Chapters = [new(TimeSpan.FromSeconds(10), "Start"), new(TimeSpan.FromSeconds(20), ""), new(TimeSpan.FromSeconds(30), "End")] };

        var markdown = TranscriptMarkdown.Write(
            info,
            new CaptionTrack("en", CaptionKind.Manual, "en"),
            [new(TimeSpan.FromSeconds(2), "early"), new(TimeSpan.FromSeconds(31), "late")]);

        Assert.EndsWith("## Start\n\n[00:02] early\n\n## 00:20\n\n## End\n\n[00:31] late\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void The_transcript_file_takes_the_video_name()
    {
        Assert.Equal(
            @"C:\Videos\Barış Özcan\2026-12-04 - Apple Bu Kez Neyden Vazgeçti？.transcript.md",
            TranscriptFiles.PathFor(@"C:\Videos\Barış Özcan\2026-12-04 - Apple Bu Kez Neyden Vazgeçti？.mkv"));
        Assert.Equal(@"C:\data\work\7\captions.tr-orig.vtt", TranscriptFiles.CaptionPath(@"C:\data\work\7", "tr-orig"));
    }

    private static TranscriptInfo Info() =>
        new(new ResolvedVideo("youtube", "abc", "Title", null, null, null, null, null, null, null, null), null, null, [], CaptionListing.Empty);

    private static string Write(string info, string vtt, CaptionTrack track) =>
        TranscriptMarkdown.Write(TranscriptFixtures.Info(info), track, TranscriptLines.From(TranscriptFixtures.Vtt(vtt)));
}
