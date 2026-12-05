using System.Text.Json.Nodes;
using YoutubeDownloadHelper.Core.Transcripts;

namespace YoutubeDownloadHelper.Core.Tests.Transcripts;

public sealed class CaptionSelectorTests
{
    [Theory]
    // language en; manual en, de-DE, ja, …; automatic en-orig and translations.
    [InlineData("rick-astley", "en", CaptionKind.Manual, "en")]
    // language tr; a named manual track and tr-orig.
    [InlineData("apple-duo", "tr-KZrcWfPZoKc", CaptionKind.Manual, "tr")]
    // Two named manual tracks (CC1, DTVCC1): the first one.
    [InlineData("artemis-acceleration", "en-uYU-mmqFLq8", CaptionKind.Manual, "en")]
    // language en-US matches the en tracks.
    [InlineData("artemis-special-event", "en-uYU-mmqFLq8", CaptionKind.Manual, "en")]
    // No language and no -orig track: the first manual track.
    [InlineData("me-at-the-zoo", "en", CaptionKind.Manual, "en")]
    public void A_manual_track_in_the_original_language_wins(string fixture, string key, CaptionKind kind, string language) =>
        Assert.Equal(new CaptionTrack(key, kind, language), CaptionSelector.Select(TranscriptFixtures.Info(fixture).Captions));

    [Theory]
    [InlineData("rick-astley", "en-orig", "en")]
    [InlineData("apple-duo", "tr-orig", "tr")]
    [InlineData("artemis-acceleration", "en-orig", "en")]
    // 21 -orig tracks (one per dubbed audio track): the one in the video's language (en-US), not the first (ar-orig).
    [InlineData("artemis-special-event", "en-orig", "en")]
    public void Without_a_manual_track_the_original_speech_recognition_track_is_taken(string fixture, string key, string language)
    {
        var info = TranscriptFixtures.Info(fixture, json => json["subtitles"] = new JsonObject());

        Assert.Equal(new CaptionTrack(key, CaptionKind.Automatic, language), CaptionSelector.Select(info.Captions));
    }

    [Fact]
    public void A_manual_track_in_another_language_is_not_taken()
    {
        // Rick Astley with only the German and Japanese manual tracks: en-orig, not de-DE.
        var info = TranscriptFixtures.Info("rick-astley", json =>
        {
            var subtitles = json["subtitles"]!.AsObject();
            subtitles.Remove("en");
        });

        Assert.Equal(new CaptionTrack("en-orig", CaptionKind.Automatic, "en"), CaptionSelector.Select(info.Captions));
    }

    [Fact]
    public void Auto_translations_are_never_taken()
    {
        // Turkish video without manual tracks and without tr-orig: the automatic "tr" and "en" keys are not taken.
        var info = TranscriptFixtures.Info("apple-duo", json =>
        {
            json["subtitles"] = new JsonObject();
            json["automatic_captions"]!.AsObject().Remove("tr-orig");
        });

        Assert.Null(CaptionSelector.Select(info.Captions));
    }

    [Fact]
    public void A_video_without_captions_has_no_track() =>
        Assert.Null(CaptionSelector.Select(TranscriptFixtures.Info("piano-no-captions").Captions));

    [Fact]
    public void Without_a_language_the_original_audio_track_decides()
    {
        // No language field: the format with language_preference 10 (en-US) picks en-orig among 21 -orig tracks.
        var info = TranscriptFixtures.Info("artemis-special-event", json =>
        {
            json["language"] = null;
            json["subtitles"] = new JsonObject();
        });

        Assert.Equal(new CaptionTrack("en-orig", CaptionKind.Automatic, "en"), CaptionSelector.Select(info.Captions));
    }

    [Fact]
    public void Without_a_language_or_original_audio_track_several_original_tracks_are_ambiguous()
    {
        var info = TranscriptFixtures.Info("artemis-special-event", json =>
        {
            json["language"] = null;
            json["formats"] = new JsonArray();
            json["subtitles"] = new JsonObject();
        });

        Assert.Null(CaptionSelector.Select(info.Captions));
    }

    [Fact]
    public void Without_a_language_the_only_original_track_decides()
    {
        var info = TranscriptFixtures.Info("apple-duo", json =>
        {
            json["language"] = null;
            json["subtitles"] = new JsonObject();
        });

        Assert.Equal(new CaptionTrack("tr-orig", CaptionKind.Automatic, "tr"), CaptionSelector.Select(info.Captions));
    }

    [Fact]
    public void Tracks_without_a_vtt_format_are_not_listed()
    {
        var captions = TranscriptInfo.Parse("""
            {"id": "x", "language": "en",
             "subtitles": {"live_chat": [{"ext": "json"}], "en": [{"ext": "srv3"}], "en-GB": [{"ext": "vtt"}]},
             "automatic_captions": {"en-orig": [{"ext": "json3"}]}}
            """)!.Captions;

        Assert.Equal(["en-GB"], captions.Manual);
        Assert.Empty(captions.Automatic);
        Assert.Equal(new CaptionTrack("en-GB", CaptionKind.Manual, "en-GB"), CaptionSelector.Select(captions));
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("en-orig", "en")]
    [InlineData("en-US-orig", "en-US")]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("es-419", "es-419")]
    [InlineData("zh-Hans", "zh-Hans")]
    [InlineData("tr-KZrcWfPZoKc", "tr")]
    [InlineData("en-uYU-mmqFLq8", "en")]
    [InlineData("en-JkeT_87f4cc", "en")]
    public void The_language_of_a_key_drops_the_track_id_and_orig(string key, string language) =>
        Assert.Equal(language, CaptionSelector.LanguageOf(key));

    [Theory]
    [InlineData("en-orig", "en-orig", "--write-auto-subs")]
    [InlineData("tr-KZrcWfPZoKc", "tr-KZrcWfPZoKc", "--write-subs")]
    [InlineData("a.b+c", @"a\.b\+c", "--write-subs")]
    public void The_sub_langs_pattern_matches_only_the_key(string key, string pattern, string option)
    {
        var track = new CaptionTrack(key, option == "--write-subs" ? CaptionKind.Manual : CaptionKind.Automatic, "x");

        Assert.Equal(pattern, track.SubLangsPattern);
        Assert.Equal(option, track.WriteOption);
    }
}
