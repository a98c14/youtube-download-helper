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

    [Fact]
    public void Times_of_today_leave_out_the_date()
    {
        var now = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 9, 0, 0, TimeSpan.Zero));
        var format = new DisplayFormatter(_localization, TimeZoneInfo.Utc, now);

        Assert.Equal("14:05", format.Time(new DateTimeOffset(2026, 11, 29, 14, 5, 0, TimeSpan.Zero)));
        Assert.Equal("30.11.2026 08:00", format.Time(new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero)));
        Assert.Equal("29.11.2026 14:05:09", format.DateTimeWithSeconds(new DateTimeOffset(2026, 11, 29, 14, 5, 9, TimeSpan.Zero)));
    }

    [Theory]
    [InlineData(0.0, "%0", "0%")]
    [InlineData(0.456, "%45", "45%")]
    [InlineData(0.999, "%99", "99%")]
    [InlineData(1.0, "%100", "100%")]
    [InlineData(double.NaN, "%0", "0%")]
    public void Percentages_round_down(double fraction, string turkish, string english)
    {
        Assert.Equal(turkish, _format.Percent(fraction));
        _localization.SetLanguage(UiLanguages.English);
        Assert.Equal(english, _format.Percent(fraction));
    }

    [Theory]
    [InlineData(0.0, "0:00")]
    [InlineData(125.4, "2:05")]
    [InlineData(3723.0, "1:02:03")]
    public void Durations(double seconds, string expected) => Assert.Equal(expected, _format.Duration(seconds));
}