using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Contracts.Errors;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Presets;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Settings;
using YoutubeDownloadHelper.Contracts.Transcripts;
using static YoutubeDownloadHelper.App.Tests.Fakes.TestItems;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>The details pane (PLAN.md §7.1, §5.2): General, Attempts &amp; errors with the raw output, and Log.</summary>
public sealed class ItemDetailsViewModelTests : IAsyncDisposable
{
    private readonly ShellHarness _shell = new();

    private ItemDetailsViewModel Details => _shell.Details;

    public ValueTask DisposeAsync() => _shell.DisposeAsync();

    [Fact]
    public async Task One_selected_item_shows_its_general_details_and_badges()
    {
        await StartAsync(
            Item(1, ItemState.Queued, 1, title: "Üye videosu", presetId: PresetIds.AudioMp3, availability: "subscriber_only", liveStatus: "is_live"),
            Item(2, ItemState.Completed, 0, filePath: @"C:\İndirmeler\Kanal\b.mp4", availability: "premium_only"),
            Item(3, ItemState.Queued, 2, folder: @"D:\Videolar"));

        Assert.False(Details.HasItem);
        Assert.Equal("Ayrıntılarını görmek için bir öğe seçin.", Details.PlaceholderText);

        Select(1);
        Assert.True(Details.HasItem);
        Assert.Equal("Üye videosu", Details.Title);
        Assert.Equal("https://fake.test/success?id=item0000001", Details.Url);
        Assert.Equal("Klasör", Details.FileLabel);
        Assert.Equal("İndirme klasörü (kanala göre alt klasör)", Details.FileText);
        Assert.Equal("Yalnızca ses (MP3)", Details.PresetText);
        Assert.Equal("Üyelere özel", Details.AvailabilityBadge);
        Assert.Equal("Canlı", Details.LiveBadge);
        Assert.Equal("2:05", Details.DurationText);
        Assert.Equal("2.01.2026", Details.UploadDateText);
        Assert.Equal("29.11.2026 10:01", Details.AddedText);
        Assert.Null(Details.NextAttemptText);

        Select(2);
        Assert.Equal("Dosya", Details.FileLabel);
        Assert.Equal(@"C:\İndirmeler\Kanal\b.mp4", Details.FileText);
        Assert.Equal("Premium", Details.AvailabilityBadge);
        Assert.Null(Details.LiveBadge);

        Select(3);
        Assert.Equal(@"D:\Videolar", Details.FileText);
        Assert.Null(Details.AvailabilityBadge);

        Select(1, 2);
        Assert.False(Details.HasItem);
        Assert.Equal("2 öğe seçili.", Details.PlaceholderText);
    }

    [Fact]
    public async Task The_transcript_line_shows_its_state_with_the_links_that_apply()
    {
        await StartAsync(
            Item(1, ItemState.Completed, 0),
            Item(2, ItemState.Completed, 0) with { Transcript = true, TranscriptState = TranscriptState.Queued },
            Item(3, ItemState.Completed, 0) with
            {
                TranscriptState = TranscriptState.Queued,
                TranscriptError = Error(ErrorCodes.RateLimited, "Rate limited"),
            },
            Item(4, ItemState.Completed, 0) with { TranscriptState = TranscriptState.Fetching },
            Item(5, ItemState.Completed, 0) with { TranscriptState = TranscriptState.Ready, TranscriptPath = @"C:\İndirmeler\Kanal\e.transcript.md" },
            Item(6, ItemState.Completed, 0) with { TranscriptState = TranscriptState.NotAvailable },
            Item(7, ItemState.Completed, 0) with { TranscriptState = TranscriptState.Failed, TranscriptError = Error(TranscriptCodes.NoFile, "No file") });

        (string? Text, bool Plain, bool Open, bool Failed) Line(long id)
        {
            Select(id);
            return (Details.TranscriptText, Details.IsTranscriptPlain, Details.CanOpenTranscript, Details.IsTranscriptFailed);
        }

        // None asked for: no line.
        Assert.Equal((null, false, false, false), Line(1));
        Assert.Equal(("Sırada", true, false, false), Line(2));
        Assert.Equal(("Bekliyor: YouTube bu bağlantıdan gelen istekleri geçici olarak sınırlıyor.", true, false, false), Line(3));
        Assert.Equal(("Alınıyor…", true, false, false), Line(4));
        Assert.Equal(("Hazır", false, true, false), Line(5));
        Assert.Equal(("Yok (bu videonun altyazısı yok)", true, false, false), Line(6));
        Assert.Equal(("Alınamadı: Transkriptin konacağı indirilmiş dosya yok.", false, false, true), Line(7));

        // The links are the queue's commands for the selected row.
        Select(5);
        _shell.Queue.OpenTranscriptCommand.Execute(null);
        _shell.Queue.ShowTranscriptInFolderCommand.Execute(null);
        Assert.Equal([@"file:C:\İndirmeler\Kanal\e.transcript.md", @"select:C:\İndirmeler\Kanal\e.transcript.md"], _shell.Shell.Opened);
        Select(7);
        await _shell.Queue.GetTranscriptCommand.ExecuteAsync(null);
        Assert.Equal("""POST /api/v1/items/transcript {"ids":[7]}""", Assert.Single(_shell.Engine.Bodies));
    }

    [Fact]
    public async Task Attempts_show_the_friendly_message_with_the_raw_output_and_the_log_lists_the_transitions()
    {
        var error = Error("error.unknown", "yt-dlp failed (exit code 1).", ("exitCode", "1"));
        var failed = Item(1, ItemState.Failed, 1, error: error);
        await StartAsync(failed);
        _shell.Engine.Details[1] = new ItemDetail(
            failed,
            [
                new ItemEventInfo(Start, null, ItemState.Queued, "added", null, null),
                new ItemEventInfo(Start.AddSeconds(1), ItemState.Queued, ItemState.Resolving, "job.started", null, null),
                new ItemEventInfo(Start.AddSeconds(5), ItemState.Resolving, ItemState.WaitingAuth, "error.auth.membersOnly", Contracts.Errors.ErrorCategory.Auth, 1),
                new ItemEventInfo(Start.AddMinutes(1), ItemState.WaitingAuth, ItemState.Queued, "auth.restored", null, null),
                new ItemEventInfo(Start.AddMinutes(1).AddSeconds(1), ItemState.Queued, ItemState.Resolving, "job.started", null, null),
                new ItemEventInfo(Start.AddMinutes(2), ItemState.Resolving, ItemState.Failed, "error.unknown", Contracts.Errors.ErrorCategory.Unknown, 1),
            ],
            [
                new AttemptInfo(1, Start.AddSeconds(1), Start.AddSeconds(5), ItemState.WaitingAuth, "error.auth.membersOnly", 1, ["[youtube] x: Downloading", "ERROR: Join this channel"]),
                new AttemptInfo(2, Start.AddMinutes(1).AddSeconds(1), Start.AddMinutes(2), ItemState.Failed, "error.unknown", 1, ["ERROR: Something went wrong"]),
            ],
            ["ERROR: Something went wrong"]);

        Select(1);
        await Details.Loading;

        var attempts = _shell.Read(() => Details.Attempts.ToList());
        Assert.Equal(["Deneme 2", "Deneme 1"], attempts.Select(a => a.Title));
        Assert.Equal("yt-dlp başarısız oldu (çıkış kodu 1). Çıktısı ayrıntılarda.", attempts[0].Message);
        Assert.Equal("Başarısız · çıkış kodu 1", attempts[0].ResultText);
        Assert.Equal("ERROR: Something went wrong", attempts[0].RawOutput);
        Assert.True(attempts[0].IsFailure);
        Assert.Equal("Bu video yalnızca kanal üyelerine açık. Üye olan bir hesapla giriş yapın.", attempts[1].Message);
        Assert.Equal($"[youtube] x: Downloading{Environment.NewLine}ERROR: Join this channel", attempts[1].RawOutput);
        Assert.Equal("29.11.2026 10:00:01 – 29.11.2026 10:00:05", attempts[1].TimeText);
        Assert.False(Details.ShowNoAttempts);

        var log = Details.LogText.Split(Environment.NewLine);
        Assert.Equal(6, log.Length);
        Assert.Equal("29.11.2026 10:00:00  Sırada (Eklendi)", log[0]);
        Assert.Equal("29.11.2026 10:00:05  Bilgi alınıyor → Giriş bekleniyor (Bu video yalnızca kanal üyelerine açık. Üye olan bir hesapla giriş yapın.)", log[2]);
        Assert.Equal("29.11.2026 10:01:00  Giriş bekleniyor → Sırada (Giriş yeniden çalışıyor)", log[3]);
        Assert.Equal("ERROR: Something went wrong", Details.OutputText);
        Assert.True(Details.HasOutput);

        _shell.Localization.SetLanguage(UiLanguages.English);
        Assert.Equal("Attempt 2", _shell.Read(() => Details.Attempts[0].Title));
        Assert.Matches(@"^11/29/2026 10:00:00\sAM  Queued \(Added\)", Details.LogText.Replace(' ', ' '));
    }

    [Fact]
    public async Task The_detail_is_fetched_again_when_the_item_changes_but_not_on_progress()
    {
        var item = Item(1, ItemState.Queued, 1);
        await StartAsync(item);
        _shell.Engine.Details[1] = new ItemDetail(item, [], [], []);
        Select(1);
        await Details.Loading;
        Assert.True(Details.ShowNoAttempts);
        Assert.Single(Fetches());

        var running = item with { State = ItemState.Downloading, UpdatedAt = Start.AddHours(1) };
        _shell.Engine.Details[1] = new ItemDetail(running, [], [new AttemptInfo(1, Start.AddHours(1), null, null, null, null, [])], []);
        _shell.Engine.Publish(EventTypes.ItemUpdated, new ItemUpdatedData(running, ItemState.Queued, "job.started"));
        await Eventually.True(() => Fetches().Count == 2);
        await _shell.Until(() => Details.Attempts.Count == 1);
        Assert.Equal("Sürüyor", _shell.Read(() => Details.Attempts[0].ResultText));
        Assert.Null(_shell.Read(() => Details.Attempts[0].Message));

        _shell.Engine.Publish(EventTypes.ItemProgress, new ItemProgressData(1, new ItemProgressInfo(ProgressPhases.Downloading, 1, 2, 3, 4, 0.5)));
        await _shell.Until(() => _shell.Queue.Find(1)!.Item.Progress is not null);
        Assert.Equal(2, Fetches().Count);
        Assert.Equal("İndiriliyor", Details.StatusText);
    }

    [Fact]
    public async Task An_item_that_is_gone_keeps_its_general_tab()
    {
        await StartAsync(Item(1, ItemState.Queued, 1));

        Select(1);
        await Details.Loading;

        Assert.True(Details.HasItem);
        Assert.Empty(_shell.Read(() => Details.Attempts.ToList()));
        Assert.False(Details.ShowNoAttempts);
        Assert.Equal(string.Empty, Details.LogText);
    }

    private async Task StartAsync(params ItemInfo[] items)
    {
        _shell.Engine.Items = items;
        await _shell.StartAndWaitAsync();
        await _shell.Until(() => _shell.Queue.TotalCount == items.Length);
    }

    private void Select(params long[] ids) => _shell.Read(() =>
    {
        _shell.Queue.Select(ids.Select(id => _shell.Queue.Find(id)!));
        return 0;
    });

    private List<string> Fetches() => [.. _shell.Engine.Requests.Where(r => r == "GET /api/v1/items/1")];
}
