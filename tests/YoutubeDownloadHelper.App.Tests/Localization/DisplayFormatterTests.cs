using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.Tests.Localization;

public sealed class DisplayFormatterTests
{
    private readonly LocalizationService _localization = new();
    private readonly DisplayFormatter _format;

    public DisplayFormatterTests() => _format = new DisplayFormatter(_localization, TimeZoneInfo.Utc);

    [Theory]
    [InlineData(0L, "0 B", "0 B")]
    [InlineData(512L, "512 B", "512 B")]
    [InlineData(1536L, "1,5 KB", "1.5 KB")]
    [InlineData(1_610_612_736L, "1,5 GB", "1.5 GB")]
    [InlineData(12_897_484L, "12,3 MB", "12.3 MB")]
    [InlineData(125_829_120L, "120 MB", "120 MB")]
    [InlineData(1_048_570L, "1 MB", "1 MB")]
    [InlineData(5_497_558_138_880L, "5 TB", "5 TB")]
    public void Sizes(long bytes, string turkish, string english)
    {
        Assert.Equal(turkish, _format.Size(bytes));
        _localization.SetLanguage(UiLanguages.English);
        Assert.Equal(english, _format.Size(bytes));
    }

    [Fact]
    public void Speeds()
    {
        Assert.Equal("12,3 MB/sn", _format.Speed(12_897_484));
        _localization.SetLanguage(UiLanguages.English);
        Assert.Equal("12.3 MB/s", _format.Speed(12_897_484));
    }

    [Theory]
    [InlineData(0.2, "1 sn", "1s")]
    [InlineData(45.0, "45 sn", "45s")]
    [InlineData(185.0, "3 dk 05 sn", "3m 05s")]
    [InlineData(3720.0, "1 sa 02 dk", "1h 02m")]
    [InlineData(180_000.0, "2 g 2 sa", "2d 2h")]
    [InlineData(null, "∞", "∞")]
    [InlineData(-1.0, "∞", "∞")]
    [InlineData(double.PositiveInfinity, "∞", "∞")]
    public void Times_left(double? seconds, string turkish, string english)
    {
        Assert.Equal(turkish, _format.Eta(seconds));
        _localization.SetLanguage(UiLanguages.English);
        Assert.Equal(english, _format.Eta(seconds));
    }

    [Fact]
    public void Dates_use_the_culture_and_the_local_time_zone()
    {
        var value = new DateTimeOffset(2026, 11, 29, 14, 5, 0, TimeSpan.Zero);
        var istanbul = new DisplayFormatter(_localization, TimeZoneInfo.CreateCustomTimeZone("UTC+3", TimeSpan.FromHours(3), "UTC+3", "UTC+3"));

        Assert.Equal("29.11.2026 14:05", _format.DateTime(value));
        Assert.Equal("29.11.2026 17:05", istanbul.DateTime(value));
        Assert.Equal("29.11.2026", _format.Date(new DateOnly(2026, 11, 29)));
        _localization.SetLanguage(UiLanguages.English);
        // ICU may put a narrow no-break space before PM.
        Assert.Matches(@"^11/29/2026 2:05\s?PM$", _format.DateTime(value).Replace(' ', ' '));
        Assert.Equal("11/29/2026", _format.Date(new DateOnly(2026, 11, 29)));
    }
}
