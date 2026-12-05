using System.Net;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Contracts.Errors;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Settings;
using YoutubeDownloadHelper.Contracts.Transcripts;
using static YoutubeDownloadHelper.App.Tests.Fakes.TestItems;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>
/// The queue table and sidebar against the fake engine (PLAN.md §7.1): filters and counts, search, sorting, live
/// updates, the commands for the selection and their enablement by item state, and drag-to-reorder.
/// </summary>
public sealed class QueueViewModelTests : IAsyncDisposable
{
    private readonly ShellHarness _shell = new();

    private QueueViewModel Queue => _shell.Queue;

    public ValueTask DisposeAsync() => _shell.DisposeAsync();

    [Fact]
    public async Task The_snapshot_shows_the_queue_in_order_then_the_history_newest_first_with_counts()
    {
        await StartAsync(
            Item(1, ItemState.Downloading, 1),
            Item(2, ItemState.Queued, 2),
            Item(3, ItemState.Paused, 3),
            Item(4, ItemState.WaitingRetry, 4),
            Item(5, ItemState.Failed, 5),
            Item(6, ItemState.Added, 6),
            Item(7, ItemState.Completed, 0, filePath: @"C:\İndirmeler\7.mp4"),
            Item(8, ItemState.Skipped, 0));

        _shell.Read(() =>
        {
            Assert.Equal([1, 2, 3, 4, 5, 6, 8, 7], Ids());
            Assert.Equal(
                [("Tümü", 8), ("İndiriliyor", 1), ("Sırada", 2), ("Duraklatıldı", 1), ("Bekliyor", 1), ("Tamamlandı", 2), ("Başarısız", 1)],
                Queue.Filters.Select(f => (f.Label, f.Count)));
            Assert.Equal(["1", "2", "3", "4", "5", "6", string.Empty, string.Empty], Queue.Rows.Select(r => r.PositionText));
            Assert.Equal("Zaten indirilmiş", Queue.Rows[6].StatusText);
            Assert.False(Queue.IsEmpty);
            return 0;
        });
    }

    [Theory]
    [InlineData(StatusFilterKind.Downloading, new long[] { 1 })]
    [InlineData(StatusFilterKind.Queued, new long[] { 2, 6 })]
    [InlineData(StatusFilterKind.Paused, new long[] { 3 })]
    [InlineData(StatusFilterKind.Waiting, new long[] { 4 })]
    [InlineData(StatusFilterKind.Failed, new long[] { 5 })]
    [InlineData(StatusFilterKind.Completed, new long[] { 8, 7 })]
    public async Task A_status_filter_shows_its_items(StatusFilterKind kind, long[] expected)
    {
        await StartAsync(
            Item(1, ItemState.Resolving, 1),
            Item(2, ItemState.Queued, 2),
            Item(3, ItemState.Paused, 3),
            Item(4, ItemState.WaitingAuth, 4),
            Item(5, ItemState.Failed, 5),
            Item(6, ItemState.Added, 6),
            Item(7, ItemState.Completed, 0),
            Item(8, ItemState.Completed, 0, updatedAt: Start.AddDays(1)));

        _shell.Read(() =>
        {
            SelectFilter(kind);
            Assert.Equal(expected, Ids());
            return 0;
        });
    }

    [Fact]
    public async Task Search_matches_title_channel_or_URL_ignoring_case_in_the_UI_language()
    {
        await StartAsync(
            Item(1, ItemState.Queued, 1, title: "İstanbul gezisi"),
            Item(2, ItemState.Queued, 2, title: "Ankara", channel: "Işık TV"),
            Item(3, ItemState.Queued, 3, title: "Başka"),
            Item(4, ItemState.Completed, 0, title: "İzmir"));

        _shell.Read(() =>
        {
            Queue.SearchText = "istanbul";
            Assert.Equal([1], Ids());
            Queue.SearchText = "ışık";
            Assert.Equal([2], Ids());
            Queue.SearchText = "item0000003";
            Assert.Equal([3], Ids());

            // With the filter too; and nothing found is told apart from an empty queue.
            Queue.SearchText = "izmir";
            Assert.Equal([4], Ids());
            SelectFilter(StatusFilterKind.Queued);
            Assert.Empty(Queue.Rows);
            Assert.True(Queue.ShowNoMatch);
            Assert.False(Queue.IsEmpty);

            Queue.SearchText = "  ";
            Assert.Equal([1, 2, 3], Ids());
            Assert.False(Queue.ShowNoMatch);

            // Counts ignore the search.
            Queue.SearchText = "ankara";
            Assert.Equal(4, Queue.Filters[0].Count);
            return 0;
        });
    }

    [Fact]
    public async Task Sorting_by_a_column_toggles_its_direction_and_only_queue_order_allows_reordering()
    {
        await StartAsync(
            Item(1, ItemState.Queued, 1, title: "Çay", size: 300),
            Item(2, ItemState.Downloading, 2, title: "bal", size: 100),
            Item(3, ItemState.Failed, 3, title: "Ana", size: null),
            Item(4, ItemState.Completed, 0, title: "Zeytin", size: 200));

        _shell.Read(() =>
        {
            Assert.True(Queue.CanReorder);
            Queue.SortBy(QueueColumn.Title);
            Assert.Equal([3, 2, 1, 4], Ids());
            Assert.False(Queue.CanReorder);
            Queue.SortBy(QueueColumn.Title);
            Assert.True(Queue.SortDescending);
            Assert.Equal([4, 1, 2, 3], Ids());

            Queue.SortBy(QueueColumn.Size);
            Assert.False(Queue.SortDescending);
            Assert.Equal([3, 2, 4, 1], Ids());

            Queue.SortBy(QueueColumn.Status);
            Assert.Equal([2, 1, 3, 4], Ids());

            Queue.SortBy(QueueColumn.Position);
            Assert.Equal([1, 2, 3, 4], Ids());
            Assert.True(Queue.CanReorder);
            return 0;
        });
    }

    [Fact]
    public async Task Live_events_update_rows_in_place_counts_the_total_speed_and_the_order()
    {
        await StartAsync(Item(1, ItemState.Queued, 1), Item(2, ItemState.Queued, 2));
        var first = _shell.Read(() => Queue.Find(1)!);
        _shell.Read(() =>
        {
            Queue.Select([first]);
            return 0;
        });

        _shell.Engine.Publish(EventTypes.ItemUpdated, new ItemUpdatedData(Item(1, ItemState.Downloading, 1), ItemState.Resolving, null));
        _shell.Engine.Publish(EventTypes.ItemProgress, new ItemProgressData(1, new ItemProgressInfo(ProgressPhases.Downloading, 512, 1024 * 1024, 2.5 * 1024 * 1024, 30, 0.5)));
        await _shell.Until(() => Queue.TotalSpeed > 0);
        _shell.Read(() =>
        {
            Assert.Same(first, Queue.Find(1));
            Assert.Equal("İndiriliyor", first.StatusText);
            Assert.Equal("%50", first.ProgressText);
            Assert.Equal("1 MB", first.SizeText);
            Assert.Equal("2,5 MB/sn", first.SpeedText);
            Assert.Equal("30 sn", first.EtaText);
            Assert.Equal("↓ 2,5 MB/sn", Queue.TotalSpeedText);
            Assert.Equal(1, Queue.Filters[(int)StatusFilterKind.Downloading].Count);
            Assert.True(Queue.PauseCommand.CanExecute(null));
            return 0;
        });

        // A new item at the top, then a reorder.
        _shell.Engine.Publish(EventTypes.ItemAdded, new ItemAddedData(Item(3, ItemState.Queued, 3)));
        _shell.Engine.Publish(EventTypes.QueueReordered, new QueueReorderedData([new(3, 1), new(1, 2), new(2, 3)]));
        await _shell.Until(() => Ids().SequenceEqual([3, 1, 2]));

        // It completes: the same row moves to the history and stays selected; the speed is gone.
        _shell.Engine.Publish(EventTypes.ItemUpdated, new ItemUpdatedData(Item(1, ItemState.Completed, 0, filePath: @"C:\d\1.mp4"), ItemState.Downloading, "job.completed"));
        _shell.Engine.Publish(EventTypes.QueueReordered, new QueueReorderedData([new(2, 2)]));
        await _shell.Until(() => Ids().SequenceEqual([3, 2, 1]));
        _shell.Read(() =>
        {
            Assert.Same(first, Queue.Find(1));
            Assert.Equal([first], Queue.SelectedItems);
            Assert.False(first.InQueue);
            Assert.Equal("%100", first.ProgressText);
            Assert.Equal(0, Queue.TotalSpeed);
            Assert.Equal(1, Queue.Filters[(int)StatusFilterKind.Completed].Count);
            Assert.False(Queue.PauseCommand.CanExecute(null));
            Assert.True(Queue.OpenFileCommand.CanExecute(null));
            return 0;
        });

        // Removed: gone, and no longer selected.
        _shell.Engine.Publish(EventTypes.ItemRemoved, new ItemRemovedData(1));
        await _shell.Until(() => Ids().SequenceEqual([3, 2]));
        _shell.Read(() =>
        {
            Assert.Empty(Queue.SelectedItems);
            Assert.Equal(2, Queue.Filters[0].Count);
            return 0;
        });
    }

    [Fact]
    public async Task A_row_that_leaves_the_filter_leaves_the_view_and_the_selection()
    {
        await StartAsync(Item(1, ItemState.Downloading, 1), Item(2, ItemState.Downloading, 2));
        _shell.Read(() =>
        {
            SelectFilter(StatusFilterKind.Downloading);
            Queue.Select(Queue.Rows);
            return 0;
        });

        _shell.Engine.Publish(EventTypes.ItemUpdated, new ItemUpdatedData(Item(2, ItemState.Failed, 2, error: Error("error.unavailable.private", "Private.")), ItemState.Downloading, "error.unavailable.private"));
        await _shell.Until(() => Ids().SequenceEqual([1]));
        _shell.Read(() =>
        {
            Assert.Equal([1], Queue.SelectedItems.Select(r => r.Id));
            Assert.Equal(1, Queue.Filters[(int)StatusFilterKind.Failed].Count);
            var failed = Queue.Find(2)!;
            Assert.True(failed.HasError);
            Assert.Equal("Bu video gizli.", failed.ErrorText);
            return 0;
        });
    }

    [Theory]
    [InlineData(ItemState.Queued, true, false, false)]
    [InlineData(ItemState.Added, true, false, false)]
    [InlineData(ItemState.Downloading, true, false, false)]
    [InlineData(ItemState.Paused, false, true, false)]
    [InlineData(ItemState.WaitingRetry, true, false, true)]
    [InlineData(ItemState.WaitingAuth, true, false, true)]
    [InlineData(ItemState.WaitingToolFix, true, false, true)]
    [InlineData(ItemState.Failed, false, false, true)]
    public async Task The_commands_follow_the_item_state(ItemState state, bool pause, bool resume, bool retry)
    {
        await StartAsync(Item(1, state, 1));
        _shell.Read(() =>
        {
            Assert.False(Queue.PauseCommand.CanExecute(null));
            Assert.False(Queue.RemoveCommand.CanExecute(null));
            Queue.Select(Queue.Rows);
            Assert.Equal(pause, Queue.PauseCommand.CanExecute(null));
            Assert.Equal(resume, Queue.ResumeCommand.CanExecute(null));
            Assert.Equal(retry, Queue.RetryCommand.CanExecute(null));
            Assert.True(Queue.MoveToTopCommand.CanExecute(null));
            Assert.True(Queue.MoveToBottomCommand.CanExecute(null));
            Assert.True(Queue.RemoveCommand.CanExecute(null));
            Assert.True(Queue.RemoveAndDeleteFilesCommand.CanExecute(null));
            Assert.True(Queue.CopyUrlCommand.CanExecute(null));
            Assert.False(Queue.OpenFileCommand.CanExecute(null));
            Assert.False(Queue.OpenFolderCommand.CanExecute(null));
            return 0;
        });
    }

    [Fact]
    public async Task History_items_can_be_opened_and_removed_but_not_moved_or_paused()
    {
        await StartAsync(Item(1, ItemState.Completed, 0, filePath: @"C:\İndirmeler\Kanal\a.mp4"), Item(2, ItemState.Queued, 1, folder: @"D:\Videolar"));
        _shell.Read(() =>
        {
            Queue.Select([Queue.Find(1)!]);
            Assert.False(Queue.MoveToTopCommand.CanExecute(null));
            Assert.False(Queue.PauseCommand.CanExecute(null));
            Assert.False(Queue.RetryCommand.CanExecute(null));
            Assert.True(Queue.RemoveAndDeleteFilesCommand.CanExecute(null));
            Assert.True(Queue.OpenFileCommand.CanExecute(null));
            Assert.True(Queue.OpenFolderCommand.CanExecute(null));
            return 0;
        });

        Queue.OpenFileCommand.Execute(null);
        Queue.OpenFolderCommand.Execute(null);

        // Before it has a file, Open folder opens the item's own folder.
        _shell.Read(() =>
        {
            Queue.Select([Queue.Find(2)!]);
            Assert.False(Queue.OpenFileCommand.CanExecute(null));
            return 0;
        });
        Queue.OpenFolderCommand.Execute(null);
        Assert.Equal([@"file:C:\İndirmeler\Kanal\a.mp4", @"select:C:\İndirmeler\Kanal\a.mp4", @"D:\Videolar"], _shell.Shell.Opened);

        // Opening is for one row only.
        _shell.Read(() =>
        {
            Queue.Select(Queue.Rows);
            Assert.False(Queue.OpenFileCommand.CanExecute(null));
            Assert.False(Queue.OpenFolderCommand.CanExecute(null));
            return 0;
        });

        // A file that cannot be opened (moved or deleted) is reported.
        _shell.Shell.Succeeds = false;
        _shell.Read(() =>
        {
            Queue.Select([Queue.Find(1)!]);
            return 0;
        });
        Queue.OpenFileCommand.Execute(null);
        Assert.Equal(@"Açılamadı: C:\İndirmeler\Kanal\a.mp4", Queue.Notice);
        Queue.DismissNoticeCommand.Execute(null);
        Assert.Null(Queue.Notice);
    }

    [Fact]
    public async Task Commands_on_a_mixed_selection_go_to_the_items_that_accept_them()
    {
        await StartAsync(Item(1, ItemState.Paused, 1), Item(2, ItemState.Downloading, 2), Item(3, ItemState.Failed, 3), Item(4, ItemState.Completed, 0));
        SelectAll();

        await Queue.PauseCommand.ExecuteAsync(null);
        await Queue.ResumeCommand.ExecuteAsync(null);
        await Queue.RetryCommand.ExecuteAsync(null);
        await Queue.MoveToTopCommand.ExecuteAsync(null);
        await Queue.MoveToBottomCommand.ExecuteAsync(null);
        await Queue.RemoveCommand.ExecuteAsync(null);
        Queue.CopyUrlCommand.Execute(null);

        Assert.Equal(
            [
                "POST /api/v1/items/2/pause",
                "POST /api/v1/items/1/resume",
                "POST /api/v1/items/3/retry",

                // Top in reverse and bottom in order, so the rows keep their order.
                """POST /api/v1/items/3/move {"to":"top"}""",
                """POST /api/v1/items/2/move {"to":"top"}""",
                """POST /api/v1/items/1/move {"to":"top"}""",
                """POST /api/v1/items/1/move {"to":"bottom"}""",
                """POST /api/v1/items/2/move {"to":"bottom"}""",
                """POST /api/v1/items/3/move {"to":"bottom"}""",
                "DELETE /api/v1/items/1",
                "DELETE /api/v1/items/2",
                "DELETE /api/v1/items/3",
                "DELETE /api/v1/items/4",
            ],
            _shell.Engine.Bodies);
        Assert.Equal(
            string.Join(Environment.NewLine, Enumerable.Range(1, 4).Select(i => $"https://fake.test/success?id=item{i:0000000}")),
            _shell.Prompts.Clipboard);
        Assert.Null(Queue.Notice);
    }

    [Fact]
    public async Task Transcript_commands_follow_the_item_and_transcript_state()
    {
        await StartAsync(
            Item(1, ItemState.Completed, 0),
            Item(2, ItemState.Completed, 0) with { TranscriptState = TranscriptState.Ready, TranscriptPath = @"C:\İndirmeler\Kanal\b.transcript.md" },
            Item(3, ItemState.Completed, 0) with { TranscriptState = TranscriptState.Fetching },
            Item(4, ItemState.Completed, 0) with { TranscriptState = TranscriptState.Failed },
            Item(5, ItemState.Queued, 1) with { Transcript = true, TranscriptState = TranscriptState.Queued });

        (bool Open, bool Get, string Header) Menu(params long[] ids) => _shell.Read(() =>
        {
            Queue.Select(ids.Select(id => Queue.Find(id)!));
            return (Queue.OpenTranscriptCommand.CanExecute(null), Queue.GetTranscriptCommand.CanExecute(null), Queue.GetTranscriptHeader);
        });

        Assert.Equal((false, true, "Transkripti al"), Menu(1));
        Assert.Equal((true, true, "Transkripti yeniden al"), Menu(2));
        Assert.Equal((false, true, "Transkripti yeniden al"), Menu(4));

        // Being fetched: nothing to get; a download in the queue has no transcript to get yet.
        Assert.Equal((false, false, "Transkripti al"), Menu(3));
        Assert.Equal((false, false, "Transkripti al"), Menu(5));

        // Several rows: Open is for one; "again" only when every row it applies to had one asked for.
        Assert.Equal((false, true, "Transkripti al"), Menu(1, 2));
        Assert.Equal((false, true, "Transkripti yeniden al"), Menu(2, 3, 4, 5));

        // One request for the rows it applies to (all or nothing on the engine's side): not 3 (fetching) nor 5 (queued).
        SelectAll();
        await Queue.GetTranscriptCommand.ExecuteAsync(null);
        Assert.Equal(["""POST /api/v1/items/transcript {"ids":[4,2,1]}"""], _shell.Engine.Bodies);

        // A transcript that cannot be opened (moved or deleted) is reported.
        _shell.Shell.Succeeds = false;
        Menu(2);
        Queue.OpenTranscriptCommand.Execute(null);
        Assert.Equal(@"Açılamadı: C:\İndirmeler\Kanal\b.transcript.md", Queue.Notice);
    }

    [Theory]
    [InlineData(TranscriptState.None, false, TranscriptIcon.None, null)]
    [InlineData(TranscriptState.Queued, false, TranscriptIcon.Queued, "Sırada")]
    [InlineData(TranscriptState.Queued, true, TranscriptIcon.Waiting, "Bekliyor: YouTube bu bağlantıdan gelen istekleri geçici olarak sınırlıyor.")]
    [InlineData(TranscriptState.Fetching, false, TranscriptIcon.Fetching, "Alınıyor…")]
    [InlineData(TranscriptState.Ready, false, TranscriptIcon.Ready, "Hazır")]
    [InlineData(TranscriptState.NotAvailable, false, TranscriptIcon.NotAvailable, "Yok (bu videonun altyazısı yok)")]
    [InlineData(TranscriptState.Failed, true, TranscriptIcon.Failed, "Alınamadı: YouTube bu bağlantıdan gelen istekleri geçici olarak sınırlıyor.")]
    [InlineData(TranscriptState.Failed, false, TranscriptIcon.Failed, "Alınamadı")]
    public async Task The_transcript_column_has_an_icon_and_text_per_state(TranscriptState state, bool error, TranscriptIcon icon, string? text)
    {
        await StartAsync(Item(1, ItemState.Completed, 0) with
        {
            TranscriptState = state,
            TranscriptError = error ? Error(ErrorCodes.RateLimited, "Rate limited") : null,
        });

        var row = _shell.Read(() => Queue.Find(1)!);
        Assert.Equal(icon, row.TranscriptIcon);
        Assert.Equal(text, row.TranscriptText);
    }

    [Fact]
    public async Task Remove_and_delete_files_asks_first()
    {
        await StartAsync(Item(1, ItemState.Completed, 0, title: "Belgesel", filePath: @"C:\d\1.mp4"), Item(2, ItemState.Failed, 1));
        _shell.Read(() =>
        {
            Queue.Select([Queue.Find(1)!]);
            return 0;
        });

        _shell.Prompts.Answer = false;
        await Queue.RemoveAndDeleteFilesCommand.ExecuteAsync(null);
        Assert.Empty(_shell.Engine.Bodies);
        Assert.Equal(
            "Dosyalar silinsin mi?: \"Belgesel\" kaldırılacak ve indirilen dosyası silinecek. Bu geri alınamaz.",
            Assert.Single(_shell.Prompts.Asked));

        _shell.Prompts.Answer = true;
        SelectAll();
        await Queue.RemoveAndDeleteFilesCommand.ExecuteAsync(null);
        Assert.Contains("2 öğe kaldırılacak", _shell.Prompts.Asked[1], StringComparison.Ordinal);
        Assert.Equal(["DELETE /api/v1/items/2?deleteFiles=true", "DELETE /api/v1/items/1?deleteFiles=true"], _shell.Engine.Bodies);
    }

    [Fact]
    public async Task A_rejected_command_shows_the_engine_message_in_the_UI_language()
    {
        await StartAsync(Item(1, ItemState.Queued, 1), Item(2, ItemState.Queued, 2));
        SelectAll();
        _shell.Engine.CommandError = (HttpStatusCode.Conflict, QueueCodes.InvalidTransition);

        await Queue.PauseCommand.ExecuteAsync(null);

        // Every item was tried; one message.
        Assert.Equal(2, _shell.Engine.Bodies.Count);
        Assert.Equal("Bu öğe şu anki durumunda bunu yapamaz.", Queue.Notice);

        _shell.Engine.CommandError = null;
        await Queue.PauseCommand.ExecuteAsync(null);
        Assert.Null(Queue.Notice);
    }

    [Fact]
    public async Task Dragging_rows_moves_them_before_or_after_the_target_in_the_whole_queue()
    {
        await StartAsync(
            Item(1, ItemState.Queued, 1),
            Item(2, ItemState.Paused, 2),
            Item(3, ItemState.Queued, 3),
            Item(4, ItemState.Paused, 4),
            Item(5, ItemState.Queued, 5),
            Item(6, ItemState.Completed, 0));
        var rows = _shell.Read(() => Enumerable.Range(1, 6).ToDictionary(i => (long)i, i => Queue.Find(i)!));

        // 5 and 1 dropped above 3: in their queue order, before 3.
        await Queue.MoveAsync([rows[5], rows[1]], rows[3], after: false);
        Assert.Equal(
            ["""POST /api/v1/items/1/move {"to":"before","beforeId":3}""", """POST /api/v1/items/5/move {"to":"before","beforeId":3}"""],
            Take());

        // Below 3: before the next row of the whole queue (4), also when a filter hides it.
        _shell.Read(() =>
        {
            SelectFilter(StatusFilterKind.Queued);
            return 0;
        });
        await Queue.MoveAsync([rows[1]], rows[3], after: true);
        Assert.Equal(["""POST /api/v1/items/1/move {"to":"before","beforeId":4}"""], Take());

        // Below the last queue row, or on no row: the bottom. History rows do not move.
        await Queue.MoveAsync([rows[2], rows[6]], rows[5], after: true);
        Assert.Equal(["""POST /api/v1/items/2/move {"to":"bottom"}"""], Take());
        await Queue.MoveAsync([rows[1]], null, after: true);
        Assert.Equal(["""POST /api/v1/items/1/move {"to":"bottom"}"""], Take());

        // Onto itself, or where it already is: nothing to send.
        await Queue.MoveAsync([rows[3]], rows[3], after: false);
        await Queue.MoveAsync([rows[3]], rows[2], after: true);
        await Queue.MoveAsync([rows[1], rows[2]], rows[3], after: false);
        await Queue.MoveAsync([rows[6]], rows[1], after: false);
        Assert.Empty(Take());

        _shell.Read(() =>
        {
            Assert.True(Queue.CanMove([rows[1]]));
            Assert.False(Queue.CanMove([rows[6]]));
            Queue.SortBy(QueueColumn.Title);
            Assert.False(Queue.CanMove([rows[1]]));
            return 0;
        });
    }

    [Fact]
    public async Task Queue_blocks_show_as_banners_that_can_be_dismissed_until_raised_again()
    {
        _shell.Engine.Blocks = [QueueBlock.PausedByUser];
        await StartAsync();
        var banners = _shell.ViewModel.Blocks.Banners;
        await _shell.Until(() => banners.Count == 1);
        var paused = _shell.Read(() => banners[0]);
        Assert.Equal("İndirmeler duraklatıldı.", paused.Text);
        Assert.True(paused.CanResumeAll);
        Assert.False(paused.IsWarning);

        paused.ResumeAllCommand.Execute(null);
        await Eventually.True(() => _shell.Engine.Bodies.Contains("POST /api/v1/queue/resume"));

        _shell.Engine.Publish(EventTypes.QueueBlocked, new QueueBlockData(QueueBlock.DiskFull, null));
        await _shell.Until(() => banners.Count == 2);
        var disk = _shell.Read(() => banners[1]);
        Assert.Equal("Disk dolu. Yer açıldığında indirmeler devam eder.", disk.Text);
        Assert.True(disk.IsWarning);
        Assert.False(disk.CanResumeAll);

        _shell.Read(() =>
        {
            disk.DismissCommand.Execute(null);
            return 0;
        });
        Assert.Equal([QueueBlock.PausedByUser], _shell.Read(() => banners.Select(b => b.Block).ToList()));

        // Still raised: stays hidden. Lifted and raised again: shows again.
        _shell.Engine.Publish(EventTypes.QueueBlocked, new QueueBlockData(QueueBlock.WaitingForNetwork, null));
        await _shell.Until(() => banners.Count == 2);
        Assert.DoesNotContain(QueueBlock.DiskFull, _shell.Read(() => banners.Select(b => b.Block).ToList()));
        _shell.Engine.Publish(EventTypes.QueueUnblocked, new QueueBlockData(QueueBlock.DiskFull, null));
        _shell.Engine.Publish(EventTypes.QueueBlocked, new QueueBlockData(QueueBlock.DiskFull, null));
        await _shell.Until(() => banners.Count == 3);

        _shell.Localization.SetLanguage(UiLanguages.English);
        Assert.Equal("Downloads are paused.", _shell.Read(() => banners[0].Text));
    }

    [Fact]
    public async Task A_language_switch_updates_rows_and_filter_names()
    {
        await StartAsync(Item(1, ItemState.WaitingAuth, 1), Item(2, ItemState.Completed, 0));
        Assert.Equal("Giriş bekleniyor", _shell.Read(() => Queue.Find(1)!.StatusText));
        var changed = new List<string?>();
        _shell.Read(() =>
        {
            Queue.Find(1)!.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            return 0;
        });

        _shell.Localization.SetLanguage(UiLanguages.English);

        _shell.Read(() =>
        {
            Assert.Equal("Waiting for login", Queue.Find(1)!.StatusText);
            Assert.Equal("Best quality", Queue.Find(1)!.PresetText);
            Assert.Equal(["All", "Downloading", "Queued", "Paused", "Waiting", "Completed", "Failed"], Queue.Filters.Select(f => f.Label));
            Assert.Equal("↓ 0 B/s", Queue.TotalSpeedText);
            Assert.Contains(string.Empty, changed);
            return 0;
        });
    }

    [Fact]
    public async Task The_toolbar_Add_opens_the_add_dialog_once_connected_and_Settings_waits_for_its_window()
    {
        Assert.False(_shell.ViewModel.AddCommand.CanExecute(null));
        await StartAsync();
        await Eventually.True(() => _shell.ViewModel.AddCommand.CanExecute(null));

        _shell.ViewModel.AddCommand.Execute(null);

        Assert.Equal(1, _shell.AddDialog.Shown);
        Assert.False(_shell.ViewModel.OpenSettingsCommand.CanExecute(null));
        Assert.True(_shell.Read(() => Queue.IsEmpty));
    }

    [Fact]
    public async Task A_large_queue_is_built_once_and_live_updates_touch_one_row()
    {
        var items = Enumerable.Range(1, 3000).Select(i => Item(i, i <= 2 ? ItemState.Downloading : ItemState.Queued, i)).ToList();
        await StartAsync([.. items]);
        await _shell.Until(() => Queue.Rows.Count == 3000);
        var resets = 0;
        var other = 0;
        _shell.Read(() =>
        {
            Queue.Rows.CollectionChanged += (_, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                {
                    resets++;
                }
                else
                {
                    other++;
                }
            };
            return 0;
        });

        for (var i = 0; i < 200; i++)
        {
            _shell.Engine.Publish(EventTypes.ItemProgress, new ItemProgressData(1 + (i % 2), new ItemProgressInfo(ProgressPhases.Downloading, i, 1000, 1000 + i, 10, i / 200.0)));
        }

        await _shell.Until(() => Queue.Find(2)!.Item.Progress?.DownloadedBytes == 199);

        // Progress changes no row's place in queue order.
        _shell.Read(() =>
        {
            Assert.Equal(0, resets + other);
            Assert.Equal(1198 + 1199, Queue.TotalSpeed);
            return 0;
        });
    }

    private async Task StartAsync(params ItemInfo[] items)
    {
        _shell.Engine.Items = items;
        await _shell.StartAndWaitAsync();
        await _shell.Until(() => Queue.TotalCount == items.Length);
    }

    private List<long> Ids() => [.. Queue.Rows.Select(r => r.Id)];

    private void SelectFilter(StatusFilterKind kind) => Queue.SelectedFilter = Queue.Filters.Single(f => ((StatusFilter)f.Filter).Kind == kind);

    private void SelectAll() => _shell.Read(() =>
    {
        Queue.Select(Queue.Rows);
        return 0;
    });

    private List<string> Take()
    {
        var bodies = _shell.Engine.Bodies.ToList();
        _shell.Engine.ClearBodies();
        return bodies;
    }
}
