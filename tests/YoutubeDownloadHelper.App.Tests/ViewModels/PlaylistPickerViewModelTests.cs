using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Contracts.Resolve;
using static YoutubeDownloadHelper.App.Tests.Fakes.TestResolves;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>The playlist/channel picker: rows, selection, a channel's tabs.</summary>
public sealed class PlaylistPickerViewModelTests : IAsyncDisposable
{
    private readonly ShellHarness _shell = new();

    public ValueTask DisposeAsync() => _shell.DisposeAsync();

    [Fact]
    public async Task Rows_show_duration_badges_and_duplicates_which_start_unchecked()
    {
        var picker = await PickerAsync(Playlist("https://www.youtube.com/playlist?list=PL1", "Liste", [
            Video("aaaaaaaaaaa", "Birinci", duration: 185),
            Video("bbbbbbbbbbb", "İkinci", duration: 3723, availability: "subscriber_only", duplicate: EntryDuplicate.Downloaded),
            Video("ccccccccccc", "Üçüncü", availability: "premium_only", duplicate: EntryDuplicate.Queued),
        ], truncated: true));

        Assert.Equal("Liste", picker.Title);
        Assert.Equal("Kanal", picker.Channel);
        Assert.Empty(picker.Tabs);
        Assert.Equal("Yalnızca ilk 3 video listelendi.", picker.TruncatedNotice);
        Assert.Equal(
            [
                ("Birinci", "3:05", null, null, true),
                ("İkinci", "1:02:03", "Üyelere özel", "İndirildi", false),
                ("Üçüncü", null, "Premium", "Kuyrukta", false),
            ],
            picker.Videos.Select(v => (v.Title, v.Duration, v.Badge, v.DuplicateMarker, v.IsSelected)));
        Assert.Equal(1, picker.SelectedCount);
        Assert.Equal("1 video seçildi", picker.SelectedText);
    }

    [Fact]
    public async Task Select_all_and_none_change_every_row_and_confirming_needs_a_selection()
    {
        var picker = await PickerAsync(Playlist("https://www.youtube.com/playlist?list=PL1", "Liste", [
            Video("aaaaaaaaaaa"), Video("bbbbbbbbbbb", duplicate: EntryDuplicate.Downloaded), Video("x", url: "https://other.test/x"),
        ]));
        var confirmed = 0;
        picker.Confirmed += (_, _) => confirmed++;

        picker.SelectNoneCommand.Execute(null);
        Assert.Equal(0, picker.SelectedCount);
        Assert.False(picker.ConfirmCommand.CanExecute(null));

        picker.SelectAllCommand.Execute(null);
        Assert.Equal(3, picker.SelectedCount);
        Assert.Equal(["aaaaaaaaaaa", "bbbbbbbbbbb", "https://other.test/x"], picker.SelectedEntries.Select(e => e.Key));

        picker.Videos[0].IsSelected = false;
        Assert.Equal(2, picker.SelectedCount);
        picker.ConfirmCommand.Execute(null);
        Assert.Equal(1, confirmed);
    }

    [Fact]
    public async Task A_channel_lists_its_tabs_and_keeps_what_was_checked_in_each()
    {
        _shell.Engine.Resolutions["https://www.youtube.com/@kanal/videos"] =
            Playlist("https://www.youtube.com/@kanal/videos", "Kanal - Videolar", [Video("aaaaaaaaaaa"), Video("bbbbbbbbbbb")]);
        _shell.Engine.Resolutions["https://www.youtube.com/@kanal/shorts"] =
            Playlist("https://www.youtube.com/@kanal/shorts", "Kanal - Shorts", [Video("ccccccccccc"), Video("aaaaaaaaaaa")]);
        var picker = await PickerAsync(Playlist("https://www.youtube.com/@kanal", "Kanal", [
            Tab("https://www.youtube.com/@kanal/videos", "Videolar"), Tab("https://www.youtube.com/@kanal/shorts", "Shorts"),
        ]));

        Assert.Empty(picker.Videos);
        Assert.Equal(["Videolar", "Shorts"], picker.Tabs.Select(t => t.Title));
        Assert.False(picker.IsEmpty);
        Assert.False(picker.BackCommand.CanExecute(null));
        Assert.False(picker.SelectAllCommand.CanExecute(null));
        Assert.False(picker.ConfirmCommand.CanExecute(null));

        await picker.OpenTabCommand.ExecuteAsync(picker.Tabs[0]);
        Assert.Equal("Kanal - Videolar", picker.Title);
        Assert.Equal(2, picker.SelectedCount);
        picker.Videos[1].IsSelected = false;
        picker.BackCommand.Execute(null);
        Assert.Equal("Kanal", picker.Title);

        await picker.OpenTabCommand.ExecuteAsync(picker.Tabs[1]);
        Assert.Equal(["ccccccccccc", "aaaaaaaaaaa"], picker.Videos.Select(v => v.Key));

        // "aaaaaaaaaaa" is in both tabs: it counts once.
        Assert.Equal(["aaaaaaaaaaa", "ccccccccccc"], picker.SelectedEntries.Select(e => e.Key));
        Assert.Equal(2, picker.SelectedCount);

        // A tab opened before is not resolved again, and keeps its checks.
        picker.BackCommand.Execute(null);
        await picker.OpenTabCommand.ExecuteAsync(picker.Tabs[0]);
        Assert.False(picker.Videos[1].IsSelected);
        Assert.Equal(["https://www.youtube.com/@kanal/videos", "https://www.youtube.com/@kanal/shorts"], _shell.Engine.Resolved);
    }

    [Fact]
    public async Task A_tab_that_cannot_be_listed_says_why_and_stays_on_the_tabs()
    {
        var picker = await PickerAsync(Playlist("https://www.youtube.com/@kanal", "Kanal", [Tab("https://www.youtube.com/@kanal/streams", "Canlı")]));

        await picker.OpenTabCommand.ExecuteAsync(picker.Tabs[0]);

        Assert.Equal("Video bulunamadı (HTTP 404).", picker.Message);
        Assert.Equal("Kanal", picker.Title);
        Assert.False(picker.IsLoading);
    }

    [Fact]
    public async Task An_empty_playlist_is_empty() =>
        Assert.True((await PickerAsync(Playlist("https://www.youtube.com/playlist?list=PL1", "Boş", []))).IsEmpty);

    private async Task<PlaylistPickerViewModel> PickerAsync(ResolveResponse resolved)
    {
        await _shell.StartAndWaitAsync();
        return new PlaylistPickerViewModel(_shell.Store.Client!, _shell.Localization, _shell.Format, resolved);
    }
}
