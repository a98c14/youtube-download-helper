using YoutubeDownloadHelper.App.ViewModels;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>Reading the Add dialog's URL box and the clipboard.</summary>
public sealed class AddUrlsTests
{
    [Fact]
    public void Lines_are_trimmed_and_empty_ones_dropped() =>
        Assert.Equal(["a", "b c", "d"], AddUrls.Lines(" a \r\n\r\nb c\n\t\nd"));

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", true)]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PL123", true)]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?t=10", true)]
    [InlineData("https://m.youtube.com/shorts/dQw4w9WgXcQ", true)]
    [InlineData("https://www.youtube.com/live/dQw4w9WgXcQ", true)]
    [InlineData("HTTPS://WWW.YOUTUBE.COM/watch?v=dQw4w9WgXcQ", true)]
    [InlineData("https://www.youtube.com/playlist?list=PL123", false)]
    [InlineData("https://www.youtube.com/@kanal", false)]
    [InlineData("https://www.youtube.com/@kanal/videos", false)]
    [InlineData("https://www.youtube.com/watch", false)]
    [InlineData("https://notyoutube.com/watch?v=dQw4w9WgXcQ", false)]
    [InlineData("https://vimeo.com/123", false)]
    [InlineData("youtube.com/watch?v=dQw4w9WgXcQ", false)]
    public void YouTube_video_urls_are_recognised(string url, bool video) =>
        Assert.Equal(video, AddUrls.IsYouTubeVideo(url));

    [Theory]
    [InlineData("https://www.youtube.com/@kanal", true)]
    [InlineData("http://music.youtube.com/playlist?list=PL1", true)]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", true)]
    [InlineData("https://vimeo.com/123", false)]
    [InlineData("ftp://youtube.com/x", false)]
    [InlineData("İstanbul", false)]
    public void YouTube_urls_are_recognised(string url, bool youTube) =>
        Assert.Equal(youTube, AddUrls.IsYouTube(url));

    [Fact]
    public void The_clipboard_gives_its_youtube_urls_once_each()
    {
        var text = "look: \r\nhttps://youtu.be/a1\nhttps://vimeo.com/1\nhttps://youtu.be/a1\n https://www.youtube.com/@kanal ";
        Assert.Equal("https://youtu.be/a1" + Environment.NewLine + "https://www.youtube.com/@kanal", AddUrls.FromClipboard(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("just some text")]
    [InlineData("https://vimeo.com/1")]
    public void A_clipboard_without_youtube_urls_gives_nothing(string? text) => Assert.Null(AddUrls.FromClipboard(text));
}
