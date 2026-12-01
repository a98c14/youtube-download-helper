using System.Globalization;

namespace YoutubeDownloadHelper.FakeYtDlp;

internal sealed partial class FakeRun
{
    /// <summary>
    /// <c>--flat-playlist -J</c> for <c>playlist</c> and the channel tabs (<c>channel/videos</c>, <c>/shorts</c>,
    /// <c>/streams</c>, <c>/members</c>; <c>playlist?list=UUMO…</c> is <c>members</c> too). Entries are newest first and
    /// numbered <c>count</c> (or the number in <c>countfile</c>) down to 1, so raising it between two polls adds new uploads
    /// at the top.
    /// </summary>
    private int Listing(string? tab)
    {
        var channel = request.Text("channel", "Fake Channel");
        if (tab == "tabs")
        {
            return Tabs(channel);
        }

        if (tab == "members" && !LoggedIn)
        {
            return Fail(request.Text("membersfail") == "login"
                ? YtDlpMessages.LoginRequired
                : YtDlpMessages.PlaylistDoesNotExist("UUMO" + VideoInfo.ChannelId[2..]));
        }

        if (request.Text("failtab") is { } failing && failing == (tab ?? "playlist"))
        {
            return Fail(YtDlpMessages.HttpError((int)request.Number("status", 503)));
        }

        var letter = tab switch
        {
            null => 'p',
            "shorts" => 's',
            "streams" => 'l',
            "members" => 'm',
            _ => 'v',
        };
        var result = tab is null
            ? new PyDict { { "id", request.Text("id", "PLfakeplaylist") }, { "title", request.Text("title", "Fake playlist") } }
            : new PyDict { { "id", VideoInfo.ChannelId }, { "title", $"{channel} - {char.ToUpperInvariant(tab[0])}{tab[1..]}" } };
        return PrintListing(result, channel, letter, tab switch
        {
            "streams" => "was_live",
            _ => null,
        }, tab == "members" ? "subscriber_only" : null, playlistCount: tab is null);
    }

    /// <summary>
    /// A channel URL without a tab (<c>channel/tabs</c>): yt-dlp lists the channel's tabs as playlist entries
    /// (<c>ie_key</c> <c>YoutubeTab</c>). Each tab URL keeps this URL's query, so <c>count</c> and <c>channel</c> carry over.
    /// </summary>
    private int Tabs(string channel)
    {
        if (!options.DumpJson)
        {
            return Fail("ERROR: [fake] Only -J listings are simulated for playlists, channels and feeds.");
        }

        var query = new Uri(request.Url).Query;
        var entries = ((string[])["videos", "shorts", "streams"]).Select(tab => new PyDict
        {
            { "_type", "url" },
            { "ie_key", "YoutubeTab" },
            { "id", VideoInfo.ChannelId },
            { "url", $"https://fake.test/channel/{tab}{query}" },
            { "title", $"{channel} - {char.ToUpperInvariant(tab[0])}{tab[1..]}" },
        }).ToArray();
        console.Out(PyJson.Dumps(new PyDict
        {
            { "id", VideoInfo.ChannelId },
            { "title", channel },
            { "channel", channel },
            { "channel_id", VideoInfo.ChannelId },
            { "uploader", channel },
            { "webpage_url", request.Url },
            { "original_url", request.Url },
            { "_type", "playlist" },
            { "entries", entries },
            { "extractor", "youtube:tab" },
            { "extractor_key", "YoutubeTab" },
        }));
        return 0;
    }

    /// <summary>
    /// The auth verification: a flat fetch of the subscriptions feed succeeds only with a logged-in cookie jar.
    /// </summary>
    private int Subscriptions() => LoggedIn
        ? PrintListing(new PyDict { { "id", "subscriptions" }, { "title", "subscriptions" } }, "Fake Channel", 'f', null, null, playlistCount: false)
        : Fail(YtDlpMessages.LoginRequired);

    private int PrintListing(PyDict head, string channel, char letter, string? liveStatus, string? availability, bool playlistCount)
    {
        if (!options.DumpJson)
        {
            return Fail("ERROR: [fake] Only -J listings are simulated for playlists, channels and feeds.");
        }

        var count = Math.Max(0, (int)Count());
        var prefix = request.Text("prefix", "fk" + letter);
        var entryScenario = request.Text("entry", "success");
        var entries = Enumerable.Range(1, count).Reverse().Take(options.PlaylistEnd ?? count).Select(n =>
        {
            var id = prefix + n.ToString(CultureInfo.InvariantCulture).PadLeft(Math.Max(1, 11 - prefix.Length), '0');
            return new PyDict
            {
                { "_type", "url" },
                { "ie_key", "Youtube" },
                { "id", id },
                { "url", $"https://fake.test/{entryScenario}?id={id}" },
                { "title", string.Create(CultureInfo.InvariantCulture, $"Fake entry {n}") },
                { "duration", letter == 's' ? 30.0 : 300.0 },
                { "channel", channel },
                { "channel_id", VideoInfo.ChannelId },
                { "live_status", liveStatus },
                { "availability", availability },
            };
        }).ToArray();

        foreach (var (key, value) in new PyDict
        {
            { "channel", channel },
            { "channel_id", VideoInfo.ChannelId },
            { "uploader", channel },
            { "webpage_url", request.Url },
            { "original_url", request.Url },
            { "_type", "playlist" },
            { "entries", entries },
            { "extractor", "youtube:tab" },
            { "extractor_key", "YoutubeTab" },
            { "playlist_count", playlistCount ? count : null },
        })
        {
            head.Add(key, value);
        }

        console.Out(PyJson.Dumps(head));
        return 0;
    }

    /// <summary>The listing length: the number in the <c>countfile</c> file if given (a test changes it between polls), else <c>count</c>.</summary>
    private double Count()
    {
        if (request.Text("countfile") is { Length: > 0 } path && File.Exists(path)
            && double.TryParse(File.ReadAllText(path).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var fromFile))
        {
            return fromFile;
        }

        return request.Number("count", 5);
    }
}
