using System.IO;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Contracts.Auth;

namespace YoutubeDownloadHelper.App.Tests.Services;

/// <summary>The login window's cookie rules (docs/spikes/webview2-login.md) and its WebView2 profile.</summary>
public sealed class LoginCookiesTests
{
    [Theory]
    [InlineData(".youtube.com", true)]
    [InlineData("youtube.com", true)]
    [InlineData("www.youtube.com", true)]
    [InlineData("accounts.youtube.com", true)]
    [InlineData(".YOUTUBE.COM", true)]
    [InlineData(".google.com", false)]
    [InlineData(".google.com.tr", false)]
    [InlineData("notyoutube.com", false)]
    [InlineData("youtube.com.evil.example", false)]
    public void Only_youtube_com_and_its_subdomains_count(string domain, bool expected) =>
        Assert.Equal(expected, LoginCookies.IsYouTube(domain));

    [Fact]
    public void Sign_in_is_complete_with_login_info_and_sapisid_on_youtube_com()
    {
        CookieInfo loginInfo = new(".youtube.com", "/", "LOGIN_INFO", "a");
        CookieInfo sapisid = new(".youtube.com", "/", "SAPISID", "b");

        Assert.True(LoginCookies.IsSignedIn([loginInfo, sapisid, new(".youtube.com", "/", "PREF", "c")]));
        Assert.False(LoginCookies.IsSignedIn([loginInfo]));
        Assert.False(LoginCookies.IsSignedIn([loginInfo, sapisid with { Domain = ".google.com" }]));
        Assert.False(LoginCookies.IsSignedIn([loginInfo, sapisid with { Value = string.Empty }]));
        Assert.False(LoginCookies.IsSignedIn([]));
    }

    [Fact]
    public void The_export_keeps_youtube_com_once_per_domain_path_and_name()
    {
        IReadOnlyList<CookieInfo> cookies =
        [
            new(".youtube.com", "/", "SID", "old"),
            new(".google.com", "/", "SID", "google"),
            new(".google.com.tr", "/", "SID", "country"),
            new("accounts.youtube.com", "/", "SID", "host-only"),
            new(".YouTube.com", "/", "SID", "new"),
            new(".youtube.com", "/watch", "SID", "other-path"),
        ];

        var kept = LoginCookies.YouTubeOnly(cookies);

        Assert.Equal(["host-only", "new", "other-path"], kept.Select(c => c.Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Deleting_the_profile_waits_for_its_user_and_removes_the_folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "YoutubeDownloadHelper.App.Tests", $"webview-profile ı {Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(folder, "EBWebView", "Default"));
        await File.WriteAllTextAsync(Path.Combine(folder, "EBWebView", "Default", "Cookies"), "x", TestContext.Current.CancellationToken);
        using var profile = new WebViewProfile(folder);

        var use = await profile.UseAsync(TestContext.Current.CancellationToken);
        var delete = profile.DeleteAsync(TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(delete.IsCompleted);
        Assert.True(Directory.Exists(folder));

        use.Dispose();
        Assert.True(await delete);
        Assert.False(Directory.Exists(folder));
        Assert.True(await profile.DeleteAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Deleting_a_locked_profile_gives_up_after_its_timeout()
    {
        var folder = Path.Combine(Path.GetTempPath(), "YoutubeDownloadHelper.App.Tests", $"webview-profile {Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "lock");
        using var profile = new WebViewProfile(folder) { DeleteTimeout = TimeSpan.FromMilliseconds(600) };
        try
        {
            using (new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.False(await profile.DeleteAsync(TestContext.Current.CancellationToken));
            }

            Assert.True(await profile.DeleteAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
