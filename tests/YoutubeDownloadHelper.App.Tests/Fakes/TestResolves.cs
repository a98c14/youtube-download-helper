using YoutubeDownloadHelper.Contracts.Resolve;

namespace YoutubeDownloadHelper.App.Tests.Fakes;

/// <summary><c>POST /resolve</c> answers for the fake engine.</summary>
public static class TestResolves
{
    public static ResolvedEntry Video(
        string id,
        string? title = null,
        double? duration = null,
        string? availability = null,
        EntryDuplicate? duplicate = null,
        string? url = null) =>
        new(ResolvedEntryKind.Video, url ?? "https://www.youtube.com/watch?v=" + id, url is null ? "youtube" : "generic", url is null ? id : null,
            title ?? "Video " + id, "Kanal", null, duration, availability, null, null, duplicate, duplicate is null ? null : 7);

    public static ResolvedEntry Tab(string url, string title) =>
        new(ResolvedEntryKind.Playlist, url, "youtube:tab", null, title, "Kanal", null, null, null, null, null, null, null);

    public static ResolveResponse Playlist(string url, string title, IReadOnlyList<ResolvedEntry> entries, bool truncated = false) =>
        new(ResolveKind.Playlist, url, "PL1", title, "Kanal", "UC1", entries.Count, truncated, entries);

    public static ResolveResponse SingleVideo(string url, string title) =>
        new(ResolveKind.Video, url, "v1", title, "Kanal", "UC1", 1, false, [Video("v1", title, url: url)]);
}
