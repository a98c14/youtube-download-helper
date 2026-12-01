namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>Reads the Add dialog's URL box and the clipboard. Hosts and paths compare ordinally (PLAN.md culture rule).</summary>
public static class AddUrls
{
    private static readonly string[] YouTubeHosts = ["youtube.com", "youtu.be", "youtube-nocookie.com"];

    /// <summary>The non-empty lines, trimmed, in order.</summary>
    public static IReadOnlyList<string> Lines(string? text) =>
        string.IsNullOrEmpty(text)
            ? []
            : text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>An absolute http(s) URL, the only kind <c>/resolve</c> and <c>/items</c> accept.</summary>
    public static bool IsHttpUrl(string text) => TryHttpUrl(text, out _);

    /// <summary>A YouTube URL (youtube.com and its subdomains, youtu.be): what the Add dialog takes from the clipboard.</summary>
    public static bool IsYouTube(string text) => TryHttpUrl(text, out var uri) && IsYouTubeHost(uri.Host);

    /// <summary>
    /// A single YouTube video (<c>/watch?v=</c>, <c>youtu.be/&lt;id&gt;</c>, <c>/shorts/</c>, <c>/live/</c>, <c>/embed/</c>),
    /// even with <c>list=</c>, as the engine reads it (PLAN.md §6.2): it is added as it is, without the picker.
    /// </summary>
    public static bool IsYouTubeVideo(string text)
    {
        if (!TryHttpUrl(text, out var uri) || !IsYouTubeHost(uri.Host))
        {
            return false;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (string.Equals(uri.Host, "youtu.be", StringComparison.Ordinal))
        {
            return segments.Length == 1;
        }

        if (segments is ["watch"])
        {
            return uri.Query.TrimStart('?').Split('&').Any(p => p.StartsWith("v=", StringComparison.Ordinal) && p.Length > 2);
        }

        return segments is ["shorts" or "live" or "embed" or "v", _];
    }

    /// <summary>The clipboard's YouTube URLs, one per line; null when it holds none (the URL box then stays empty).</summary>
    public static string? FromClipboard(string? clipboard)
    {
        var urls = Lines(clipboard).Where(IsYouTube).Distinct(StringComparer.Ordinal).ToList();
        return urls.Count == 0 ? null : string.Join(Environment.NewLine, urls);
    }

    private static bool TryHttpUrl(string text, out Uri uri) =>
        Uri.TryCreate(text, UriKind.Absolute, out uri!) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && !string.IsNullOrEmpty(uri.Host);

    private static bool IsYouTubeHost(string host) =>
        YouTubeHosts.Any(h => string.Equals(host, h, StringComparison.Ordinal) || host.EndsWith("." + h, StringComparison.Ordinal));
}
