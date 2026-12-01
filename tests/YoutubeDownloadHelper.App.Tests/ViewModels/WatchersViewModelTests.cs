using System.Net;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Watchers;
using static YoutubeDownloadHelper.App.Tests.Fakes.TestItems;
using static YoutubeDownloadHelper.App.Tests.Fakes.TestWatchers;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>The sidebar's watchers section ("N new") and the Watchers window.</summary>
public sealed class WatchersViewModelTests : IAsyncDisposable
{
    private readonly ShellHarness _shell = new();
    private readonly FakeWatcherEditor _editor = new();

    public ValueTask DisposeAsync() => _shell.DisposeAsync();

    [Fact]
    public async Task The_sidebar_lists_each_watcher_with_its_items_and_new_items()
    {
        _shell.Engine.Watchers = [Watcher(1, "Kanal A"), Watcher(2, title: null)];
        _shell.Engine.Items = [Item(1, ItemState.Queued, 1) with { WatcherId = 1 }, Item(2, ItemState.Completed, 0) with { WatcherId = 1 }, Item(3, ItemState.Queued, 2)];
        await _shell.StartAndWaitAsync();
        var queue = _shell.Queue;

        await _shell.Until(() => queue.WatcherFilters.Count == 2 && queue.WatcherFilters[0].Count == 2);
        _shell.Read(() =>
        {
            Assert.True(queue.HasWatchers);
            Assert.Equal(["Kanal A", "https://www.youtube.com/@kanal2"], queue.WatcherFilters.Select(f => f.Label));
            Assert.Equal([2, 0], queue.WatcherFilters.Select(f => f.Count));
            Assert.Equal([2, 0], queue.WatcherFilters.Select(f => f.NewCount));
            Assert.Equal("2 yeni", queue.WatcherFilters[0].NewText);
            Assert.Equal(string.Empty, queue.WatcherFilters[1].NewText);
            return 0;
        });

        // Selecting the watcher shows its items and sees them; one queued later while it is shown is seen too.
        _shell.Read(() => queue.SelectedFilter = queue.WatcherFilters[0]);
        _shell.Read(() =>
        {
            Assert.Equal([1L, 2L], queue.Rows.Select(r => r.Id).Order());
            Assert.Equal(0, queue.WatcherFilters[0].NewCount);
            return 0;
        });
        _shell.Engine.Publish(EventTypes.ItemAdded, new ItemAddedData(Item(4, ItemState.Queued, 3) with { WatcherId = 1 }));
        await _shell.Until(() => queue.WatcherFilters[0].Count == 3);
        Assert.Equal(0, _shell.Read(() => queue.WatcherFilters[0].NewCount));

        // Shown elsewhere, the next one is new, and stays seen across restarts (app.json).
        _shell.Read(() => queue.SelectedFilter = queue.Filters[0]);
        _shell.Engine.Publish(EventTypes.ItemAdded, new ItemAddedData(Item(5, ItemState.Queued, 4) with { WatcherId = 1 }));
        await _shell.Until(() => queue.WatcherFilters[0].NewCount == 1);
        Assert.Equal(4, new WatcherViewedMarks(_shell.Preferences).Get(1));
        Assert.Equal(4, _shell.Preferences.Load().WatcherViewed![1]);
    }

    [Fact]
    public async Task Watchers_follow_the_engine_and_a_removed_selected_one_shows_all()
    {
        _shell.Engine.Watchers = [Watcher(1, "Kanal A")];
        await _shell.StartAndWaitAsync();
        var queue = _shell.Queue;
        await _shell.Until(() => queue.WatcherFilters.Count == 1);
        Assert.True(_shell.Read(() => queue.SelectWatcher(1)));
        Assert.False(_shell.Read(() => queue.SelectWatcher(9)));

        _shell.Engine.Publish(EventTypes.WatcherUpdated, new WatcherUpdatedData(Watcher(1, "Yeni ad")));
        _shell.Engine.Publish(EventTypes.WatcherUpdated, new WatcherUpdatedData(Watcher(2, "Kanal B")));
        await _shell.Until(() => queue.WatcherFilters.Count == 2 && queue.WatcherFilters[0].Label == "Yeni ad");

        _shell.Engine.Publish(EventTypes.WatcherRemoved, new WatcherRemovedData(1));
        await _shell.Until(() => queue.WatcherFilters.Count == 1);
        _shell.Read(() =>
        {
            Assert.Same(queue.Filters[0], queue.SelectedFilter);
            Assert.Equal("Kanal B", queue.WatcherFilters[0].Label);
            return 0;
        });
    }

    [Fact]
    public async Task Rows_show_each_watchers_status()
    {
        _shell.Engine.Watchers =
        [
            Watcher(1, "Kanal A", include: new WatcherIncludes(Videos: true, Shorts: true, PastStreams: true, MembersOnly: true), folder: @"D:\İzle",
                lastError: Error("error.network.timeout", "Timed out."), needsLogin: true),
            Watcher(2, "Liste", kind: WatcherKind.Playlist, enabled: false) with { LastCheckedAt = null },
        ];
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();

        await _shell.Until(() => vm.Rows.Count == 2);
        var (a, b) = _shell.Read(() => (vm.Rows[0], vm.Rows[1]));
        Assert.Equal("Kanal A", a.Name);
        Assert.Equal("Videolar, Shorts, Geçmiş yayınlar, Yalnızca üyelere", a.SourcesText);
        Assert.Equal(@"D:\İzle", a.FolderText);
        Assert.Equal("En iyi kalite", a.PresetText);
        Assert.Equal("Son kontrol: 29.11.2026 10:00", a.LastCheckedText);
        Assert.Equal("Sonraki kontrol: 29.11.2026 11:00", a.NextCheckText);
        Assert.NotNull(a.ErrorText);
        Assert.True(a.NeedsLogin);
        Assert.True(a.Enabled);

        Assert.Equal("Oynatma listesi", b.SourcesText);
        Assert.Equal("İndirme klasörü", b.FolderText);
        Assert.Equal("Henüz kontrol edilmedi", b.LastCheckedText);
        Assert.Equal("Kapalı", b.NextCheckText);
        Assert.Null(b.ErrorText);
        Assert.False(b.Enabled);

        _shell.Localization.SetLanguage(Contracts.Settings.UiLanguages.English);
        Assert.Equal("Videos, Shorts, Past streams, Members-only", a.SourcesText);
        Assert.Equal("Not checked yet", b.LastCheckedText);
    }

    [Fact]
    public async Task The_enabled_box_patches_the_watcher_and_goes_back_when_that_fails()
    {
        _shell.Engine.Watchers = [Watcher(1)];
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();
        await _shell.Until(() => vm.Rows.Count == 1);
        var row = vm.Rows[0];

        row.Enabled = false;
        await _shell.Until(() => !row.Enabled);
        Assert.Equal("""PATCH /api/v1/watchers/1 {"enabled":false}""", Assert.Single(_shell.Engine.Bodies));

        _shell.Engine.CommandError = (HttpStatusCode.NotFound, WatcherCodes.NotFound);
        var changes = new List<string?>();
        row.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        row.Enabled = true;
        await _shell.Until(() => vm.Message is not null);
        Assert.False(row.Enabled);
        Assert.Contains(nameof(WatcherRowViewModel.Enabled), changes);
    }

    [Fact]
    public async Task Check_now_shows_checking_until_the_poll_finishes()
    {
        _shell.Engine.Watchers = [Watcher(1)];
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();
        await _shell.Until(() => vm.Rows.Count == 1);
        Assert.False(vm.CheckNowCommand.CanExecute(null));
        vm.Selected = vm.Rows[0];

        await vm.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal("POST /api/v1/watchers/1/check", Assert.Single(_shell.Engine.Bodies));
        Assert.Equal("Kontrol ediliyor…", vm.Rows[0].LastCheckedText);
        _shell.Engine.Publish(EventTypes.WatcherUpdated, new WatcherUpdatedData(Watcher(1, lastCheckedAt: Start.AddMinutes(30))));
        await _shell.Until(() => vm.Rows[0].LastCheckedText == "Son kontrol: 29.11.2026 10:30");
        Assert.False(vm.Rows[0].IsChecking);
    }

    [Fact]
    public async Task Remove_asks_first_then_deletes_the_watcher()
    {
        _shell.Engine.Watchers = [Watcher(1, "Kanal A")];
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();
        await _shell.Until(() => vm.Rows.Count == 1);
        vm.Selected = vm.Rows[0];

        _shell.Prompts.Answer = false;
        await vm.RemoveCommand.ExecuteAsync(null);
        Assert.Empty(_shell.Engine.Bodies);
        Assert.Equal("İzleyiciyi kaldır: “Kanal A” izleyicisi kaldırılsın mı? Kuyruğa eklediği videolar kalır.", Assert.Single(_shell.Prompts.Asked));

        _shell.Prompts.Answer = true;
        await vm.RemoveCommand.ExecuteAsync(null);
        Assert.Equal("DELETE /api/v1/watchers/1", Assert.Single(_shell.Engine.Bodies));
        await _shell.Until(() => vm.IsEmpty);
        Assert.Null(vm.Selected);
    }

    [Fact]
    public async Task Show_its_videos_selects_the_watchers_sidebar_entry()
    {
        _shell.Engine.Watchers = [Watcher(1), Watcher(2)];
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();
        await _shell.Until(() => vm.Rows.Count == 2 && _shell.Queue.WatcherFilters.Count == 2);
        var shown = 0;
        vm.ItemsShown += (_, _) => shown++;
        vm.Selected = vm.Rows[1];

        _shell.Read(() => { vm.ShowItemsCommand.Execute(null); return 0; });

        Assert.Equal(1, shown);
        Assert.Equal(2, _shell.Read(() => _shell.Queue.SelectedFilter.WatcherId));
    }

    [Fact]
    public async Task Add_and_edit_open_the_editor()
    {
        _shell.Engine.Watchers = [Watcher(1)];
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();
        await _shell.Until(() => vm.Rows.Count == 1);
        Assert.False(vm.EditCommand.CanExecute(null));

        vm.AddCommand.Execute(null);
        vm.Selected = vm.Rows[0];
        vm.EditCommand.Execute(null);

        Assert.Equal(2, _editor.Shown.Count);
        Assert.True(_editor.Shown[0].IsNew);
        Assert.False(_editor.Shown[1].IsNew);
        Assert.Equal(vm.Rows[0].Url, _editor.Shown[1].Url);
    }

    [Fact]
    public async Task A_failed_command_shows_the_engines_reason()
    {
        _shell.Engine.Watchers = [Watcher(1)];
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();
        await _shell.Until(() => vm.Rows.Count == 1);
        vm.Selected = vm.Rows[0];
        _shell.Engine.CommandError = (HttpStatusCode.NotFound, WatcherCodes.NotFound);

        await vm.CheckNowCommand.ExecuteAsync(null);

        Assert.NotNull(vm.Message);
        Assert.False(vm.Rows[0].IsChecking);
    }

    private WatchersViewModel NewViewModel() =>
        new(_shell.Session, _shell.Localization, _shell.Format, _shell.Prompts, _editor, _shell.Queue);
}
