using YoutubeDownloadHelper.Contracts.Watchers;
using YoutubeDownloadHelper.Core.Watchers;

namespace YoutubeDownloadHelper.Core.Tests.Watchers;

public sealed class WatcherSourcesTests
{
    [Theory]
    [InlineData("https://www.youtube.com/@kanal", "https://www.youtube.com/@kanal")]
    [InlineData("https://www.youtube.com/@kanal/", "https://www.youtube.com/@kanal")]
    [InlineData("https://www.youtube.com/@kanal/videos", "https://www.youtube.com/@kanal")]
    [InlineData("https://www.youtube.com/@KANAL/Shorts", "https://www.youtube.com/@KANAL")]
    [InlineData("https://www.youtube.com/channel/UCabc/streams", "https://www.youtube.com/channel/UCabc")]
    [InlineData("https://www.youtube.com/@İlık/featured?si=x", "https://www.youtube.com/@İlık?si=x")]
    [InlineData("https://fake.test/channel/videos?count=5", "https://fake.test/channel?count=5")]
    [InlineData("https://www.youtube.com/videos", "https://www.youtube.com/videos")]
    [InlineData("  https://www.youtube.com/@kanal/playlists  ", "https://www.youtube.com/@kanal")]
    public void A_channel_url_loses_its_tab(string url, string expected) =>
        Assert.Equal(expected, WatcherSources.ChannelUrl(url));

    [Fact]
    public void A_channel_polls_its_included_tabs_and_members_only_uploads()
    {
        var watcher = Channel("https://fake.test/channel?count=5", new WatcherIncludes(true, true, true, true));

        var sources = WatcherSources.For(watcher);

        Assert.Equal(
            [
                new WatcherSource(WatcherTabs.Videos, "https://fake.test/channel/videos?count=5"),
                new WatcherSource(WatcherTabs.Shorts, "https://fake.test/channel/shorts?count=5"),
                new WatcherSource(WatcherTabs.PastStreams, "https://fake.test/channel/streams?count=5"),
                new WatcherSource(WatcherTabs.MembersOnly, "https://fake.test/playlist?list=UUMOfakechannel000000000aa&count=5"),
            ],
            sources);
    }

    [Fact]
    public void Only_included_tabs_are_polled()
    {
        var watcher = Channel("https://www.youtube.com/@kanal", new WatcherIncludes(Videos: false, Shorts: true));

        Assert.Equal([new WatcherSource(WatcherTabs.Shorts, "https://www.youtube.com/@kanal/shorts")], WatcherSources.For(watcher));
    }

    [Fact]
    public void The_members_only_uploads_are_the_UUMO_playlist()
    {
        Assert.Equal(
            "https://www.youtube.com/playlist?list=UUMOabcdefghijklmnopqrstuv",
            WatcherSources.MembersOnlyUrl("https://www.youtube.com/@kanal", "UCabcdefghijklmnopqrstuv"));
        Assert.Null(WatcherSources.MembersOnlyUrl("https://www.youtube.com/@kanal", null));
        Assert.Null(WatcherSources.MembersOnlyUrl("https://www.youtube.com/@kanal", "PLnotachannel"));
    }

    [Fact]
    public void A_channel_without_an_id_skips_the_members_only_uploads()
    {
        var watcher = Channel("https://www.youtube.com/@kanal", new WatcherIncludes(MembersOnly: true)) with { ChannelId = null };

        Assert.Equal([WatcherTabs.Videos], WatcherSources.For(watcher).Select(s => s.Tab));
    }

    [Fact]
    public void A_playlist_polls_itself_whatever_it_includes()
    {
        var watcher = Channel("https://www.youtube.com/playlist?list=PLx", new WatcherIncludes(true, true, true, true)) with { Kind = WatcherKind.Playlist };

        Assert.Equal([new WatcherSource(WatcherTabs.Playlist, "https://www.youtube.com/playlist?list=PLx")], WatcherSources.For(watcher));
        Assert.Equal(WatcherTabs.Playlist, watcher.Tabs);
    }

    private static Watcher Channel(string url, WatcherIncludes include) => new()
    {
        Id = 1,
        Url = url,
        ChannelId = "UCfakechannel000000000aa",
        Kind = WatcherKind.Channel,
        Include = include,
        PresetId = "best",
        IntervalMinutes = 60,
        Enabled = true,
        Backfill = WatcherBackfill.None,
    };
}
