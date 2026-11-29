using System.Collections.Frozen;
using YoutubeDownloadHelper.Contracts.Watchers;

namespace YoutubeDownloadHelper.Core.Watchers;

/// <summary>One listing a poll runs: a source of the watcher and the URL yt-dlp lists for it.</summary>
public sealed record WatcherSource(WatcherTabs Tab, string Url);

/// <summary>
/// The URLs a watcher polls (PLAN.md §5.5), as pure functions. A channel's tabs are its URL plus <c>/videos</c>,
/// <c>/shorts</c> or <c>/streams</c>; its members-only uploads are the playlist <c>UUMO</c> + the channel id without its
/// <c>UC</c> prefix, on the same host. The URL's query (if any) is kept on all of them.
/// </summary>
public static class WatcherSources
{
    // A channel URL's last path segment that names a tab, not the channel.
    private static readonly FrozenSet<string> TabSegments = new[]
    {
        "videos", "shorts", "streams", "live", "featured", "playlists", "community", "podcasts", "releases", "courses",
        "store", "about", "search", "posts",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The listings to run for <paramref name="watcher"/>'s sources, in poll order.</summary>
    /// <param name="watcher">The watcher.</param>
    /// <param name="tabs">The sources to list; <see cref="Watcher.Tabs"/> by default.</param>
    public static IReadOnlyList<WatcherSource> For(Watcher watcher, WatcherTabs? tabs = null)
    {
        ArgumentNullException.ThrowIfNull(watcher);
        var wanted = tabs ?? watcher.Tabs;
        if (watcher.Kind == WatcherKind.Playlist)
        {
            return wanted.HasFlag(WatcherTabs.Playlist) ? [new WatcherSource(WatcherTabs.Playlist, watcher.Url)] : [];
        }

        var sources = new List<WatcherSource>();
        if (wanted.HasFlag(WatcherTabs.Videos))
        {
            sources.Add(new WatcherSource(WatcherTabs.Videos, TabUrl(watcher.Url, "videos")));
        }

        if (wanted.HasFlag(WatcherTabs.Shorts))
        {
            sources.Add(new WatcherSource(WatcherTabs.Shorts, TabUrl(watcher.Url, "shorts")));
        }

        if (wanted.HasFlag(WatcherTabs.PastStreams))
        {
            sources.Add(new WatcherSource(WatcherTabs.PastStreams, TabUrl(watcher.Url, "streams")));
        }

        if (wanted.HasFlag(WatcherTabs.MembersOnly) && MembersOnlyUrl(watcher.Url, watcher.ChannelId) is { } members)
        {
            sources.Add(new WatcherSource(WatcherTabs.MembersOnly, members));
        }

        return sources;
    }

    /// <summary>
    /// A channel URL without its tab (<c>…/@name/videos</c> → <c>…/@name</c>), with its query; anything else trimmed. The
    /// watcher stores this.
    /// </summary>
    public static string ChannelUrl(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var (path, tail) = Split(url.Trim());
        var trimmed = path.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        var schemeEnd = trimmed.IndexOf("//", StringComparison.Ordinal);
        if (slash > schemeEnd + 1)
        {
            var last = trimmed[(slash + 1)..];
            var parent = trimmed[..slash];

            // Only below a channel (the host is not the parent): https://host/videos is no tab.
            if (TabSegments.Contains(last) && parent.LastIndexOf('/') > schemeEnd + 1)
            {
                trimmed = parent;
            }
        }

        return trimmed + tail;
    }

    /// <summary>A channel tab's URL: <paramref name="channelUrl"/> plus <c>/</c><paramref name="tab"/>, before its query.</summary>
    public static string TabUrl(string channelUrl, string tab)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(tab);
        var (path, tail) = Split(channelUrl);
        return path.TrimEnd('/') + "/" + tab + tail;
    }

    /// <summary>
    /// The members-only uploads playlist of a channel: <c>&lt;scheme&gt;://&lt;host&gt;/playlist?list=UUMO&lt;suffix&gt;</c>
    /// plus the channel URL's query, where the suffix is the channel id after <c>UC</c>. Null without a <c>UC…</c> id or
    /// an absolute URL.
    /// </summary>
    public static string? MembersOnlyUrl(string channelUrl, string? channelId)
    {
        if (channelId is not { Length: > 2 } || !channelId.StartsWith("UC", StringComparison.Ordinal)
            || !Uri.TryCreate(channelUrl, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var query = uri.Query.TrimStart('?');
        return $"{uri.Scheme}://{uri.Authority}/playlist?list=UUMO{channelId[2..]}" + (query.Length > 0 ? "&" + query : string.Empty);
    }

    private static (string Path, string Tail) Split(string url)
    {
        var end = url.IndexOfAny(['?', '#']);
        return end < 0 ? (url, string.Empty) : (url[..end], url[end..]);
    }
}
