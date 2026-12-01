using System.Globalization;
using YoutubeDownloadHelper.App.Resources;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// Sizes, speeds, times left and dates in the UI culture (PLAN.md §7.5): "1,5 GB" in Turkish, "1.5 GB" in English.
/// Sizes use 1024-based units with Windows' names (KB, MB, GB, TB), as Explorer shows them.
/// </summary>
public sealed class DisplayFormatter(LocalizationService localization, TimeZoneInfo? timeZone = null, TimeProvider? time = null)
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    private readonly TimeZoneInfo _timeZone = timeZone ?? TimeZoneInfo.Local;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private CultureInfo Culture => localization.Culture;

    /// <summary>E.g. <c>512 B</c>, <c>1,5 MB</c>, <c>120 GB</c>: one decimal below 100, none above.</summary>
    public string Size(long bytes)
    {
        if (bytes < 1024)
        {
            return string.Create(Culture, $"{Math.Max(bytes, 0)} {Units[0]}");
        }

        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        // Round first, so 1023.96 KB shows as 1 MB rather than 1024 KB.
        var rounded = Math.Round(value, value < 100 ? 1 : 0);
        if (rounded >= 1024 && unit < Units.Length - 1)
        {
            rounded = Math.Round(rounded / 1024, 1);
            unit++;
        }

        return rounded.ToString(rounded < 100 ? "0.#" : "0", Culture) + " " + Units[unit];
    }

    /// <summary>E.g. <c>12,3 MB/sn</c>.</summary>
    public string Speed(double bytesPerSecond) =>
        localization.Format(nameof(Strings.Format_Speed), Size((long)Math.Round(Math.Max(bytesPerSecond, 0))));

    /// <summary>E.g. <c>45 sn</c>, <c>3 dk 05 sn</c>, <c>1 sa 02 dk</c>, <c>2 g 4 sa</c>; ∞ when unknown or negative.</summary>
    public string Eta(TimeSpan? timeLeft)
    {
        if (timeLeft is not { } left || left < TimeSpan.Zero || left == TimeSpan.MaxValue)
        {
            return localization[nameof(Strings.Format_EtaUnknown)];
        }

        // Rounded up: "0 s" left would mean done.
        var seconds = (long)Math.Ceiling(left.TotalSeconds);
        var t = TimeSpan.FromSeconds(seconds);
        return seconds switch
        {
            < 60 => localization.Format(nameof(Strings.Format_EtaSeconds), seconds),
            < 3600 => localization.Format(nameof(Strings.Format_EtaMinutes), t.Minutes, t.Seconds.ToString("00", Culture)),
            < 86400 => localization.Format(nameof(Strings.Format_EtaHours), t.Hours, t.Minutes.ToString("00", Culture)),
            _ => localization.Format(nameof(Strings.Format_EtaDays), (long)t.TotalDays, t.Hours),
        };
    }

    /// <summary>The ETA from yt-dlp's seconds.</summary>
    public string Eta(double? seconds) =>
        Eta(seconds is { } s && double.IsFinite(s) && s >= 0 && s < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(s) : null);

    /// <summary>Local date and time in the culture's short pattern, e.g. <c>29.11.2026 14:05</c> or <c>11/29/2026 2:05 PM</c>.</summary>
    public string DateTime(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, _timeZone).ToString("g", Culture);

    /// <summary>Local date and time with seconds, for logs: e.g. <c>29.11.2026 14:05:09</c>.</summary>
    public string DateTimeWithSeconds(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, _timeZone).ToString("G", Culture);

    /// <summary>A date in the culture's short pattern.</summary>
    public string Date(DateOnly value) => value.ToString("d", Culture);

    /// <summary>Local time of day in the culture's short pattern, e.g. <c>14:05</c> or <c>2:05 PM</c>; with the date when not today.</summary>
    public string Time(DateTimeOffset value)
    {
        var local = TimeZoneInfo.ConvertTime(value, _timeZone);
        var today = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _timeZone).Date;
        return local.Date == today ? local.ToString("t", Culture) : local.ToString("g", Culture);
    }

    /// <summary>A video's length, e.g. <c>3:05</c> or <c>1:02:03</c>.</summary>
    public string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(Math.Max(seconds, 0)));
        return t.TotalHours >= 1
            ? string.Create(Culture, $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}")
            : string.Create(Culture, $"{t.Minutes}:{t.Seconds:00}");
    }

    /// <summary>A fraction as a whole percentage, rounded down (100 only when done): <c>%45</c> in Turkish, <c>45%</c> in English.</summary>
    public string Percent(double fraction) =>
        (Math.Floor((Math.Clamp(double.IsFinite(fraction) ? fraction : 0, 0, 1) * 100) + 1e-9) / 100).ToString("P0", Culture);
}
