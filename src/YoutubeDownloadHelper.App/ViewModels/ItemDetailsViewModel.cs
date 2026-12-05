using System.ComponentModel;
using System.Net.Http;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Transcripts;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>One yt-dlp run on the Attempts &amp; errors tab: what happened, and its raw output behind Details (PLAN.md §5.2).</summary>
/// <param name="Title">"Attempt 2".</param>
/// <param name="TimeText">When it started and ended.</param>
/// <param name="ResultText">The state it ended in, or "Running".</param>
/// <param name="Message">The friendly message (an error's, or why it stopped); null when it simply completed.</param>
/// <param name="RawOutput">yt-dlp's last output lines, untranslated.</param>
/// <param name="IsFailure">It ended with an error.</param>
public sealed record AttemptViewModel(string Title, string TimeText, string ResultText, string? Message, string RawOutput, bool IsFailure)
{
    public bool HasMessage => !string.IsNullOrEmpty(Message);

    public bool HasRawOutput => RawOutput.Length > 0;
}

/// <summary>
/// The details pane (PLAN.md §7.1) for the one selected row: General (from the live item), Attempts &amp; errors and Log
/// (from <c>GET /items/{id}</c>, fetched again whenever the item changes state).
/// </summary>
public sealed class ItemDetailsViewModel : ObservableObject
{
    private readonly EngineSession _session;
    private readonly QueueViewModel _queue;
    private readonly LocalizationService _localization;
    private readonly DisplayFormatter _format;
    private QueueItemViewModel? _row;
    private ItemDetail? _detail;
    private DateTimeOffset? _loadedVersion;
    private CancellationTokenSource? _loading;

    public ItemDetailsViewModel(EngineSession session, QueueViewModel queue, LocalizationService localization, DisplayFormatter format)
    {
        ArgumentNullException.ThrowIfNull(queue);
        _session = session;
        _queue = queue;
        _localization = localization;
        _format = format;
        _queue.SelectionChanged += (_, _) => OnSelectionChanged();
        _localization.LanguageChanged += (_, _) =>
        {
            BuildDetail();
            OnPropertyChanged(string.Empty);
        };
    }

    /// <summary>The row shown; null when none or several are selected.</summary>
    public QueueItemViewModel? Row => _row;

    public bool HasItem => _row is not null;

    /// <summary>"Select an item", or how many are selected.</summary>
    public string PlaceholderText => _queue.SelectedItems.Count > 1
        ? _localization.Format(nameof(Strings.Details_Many), _queue.SelectedItems.Count)
        : _localization[nameof(Strings.Details_None)];

    private ItemInfo? Item => _row?.Item;

    public string Title => _row?.Title ?? string.Empty;

    public string Url => Item?.Url ?? string.Empty;

    public string StatusText => _row?.StatusText ?? string.Empty;

    public string? ErrorText => _row?.ErrorText;

    public string FileLabel => _localization[_row?.HasFile == true ? nameof(Strings.Details_File) : nameof(Strings.Details_Folder)];

    /// <summary>The downloaded file, or where it will go.</summary>
    public string FileText => Item switch
    {
        null => string.Empty,
        { FilePath.Length: > 0 } item => item.FilePath,
        { Folder.Length: > 0 } item => item.Folder,
        _ => _localization[nameof(Strings.Details_DefaultFolder)],
    };

    public string PresetText => _row?.PresetText ?? string.Empty;

    public string ChannelText => Item?.Channel ?? string.Empty;

    public string DurationText => Item?.DurationSeconds is { } seconds ? _format.Duration(seconds) : string.Empty;

    public string UploadDateText => Item?.UploadDate is { } date ? _format.Date(date) : string.Empty;

    public string AddedText => Item is { } item ? _format.DateTime(item.CreatedAt) : string.Empty;

    public string UpdatedText => Item is { } item ? _format.DateTime(item.UpdatedAt) : string.Empty;

    /// <summary>When a waiting item is retried (or a tool-fix wait gives up); null otherwise.</summary>
    public string? NextAttemptText => Item is { NextAttemptAt: { } at } item && ItemCommands.IsWaiting(item.State) ? _format.DateTime(at) : null;

    /// <summary>
    /// The transcript line (PLAN.md §5.8): "Ready", "Not available (…)", why it failed, …; null (no line) when none was
    /// asked for. Its links (Open · Show in folder, Try again) are the queue's commands for the selected row.
    /// </summary>
    public string? TranscriptText => Item is { } item ? TranscriptTexts.Text(_localization, item) : null;

    /// <summary>The transcript failed: the line is an error, with "Try again".</summary>
    public bool IsTranscriptFailed => Item?.TranscriptState == TranscriptState.Failed;

    /// <summary>The transcript line has no links (queued, fetching, not available).</summary>
    public bool IsTranscriptPlain => TranscriptText is not null && !IsTranscriptFailed && !CanOpenTranscript;

    /// <summary>The transcript is ready: "Open · Show in folder".</summary>
    public bool CanOpenTranscript => Item is { } item && TranscriptTexts.CanOpen(item);

    /// <summary>"Members" or "Premium"; null for other videos.</summary>
    public string? AvailabilityBadge => ItemTexts.AvailabilityBadge(_localization, Item?.Availability);

    /// <summary>"Live", "Upcoming" or "Past stream"; null for a normal video.</summary>
    public string? LiveBadge => ItemTexts.LiveBadge(_localization, Item?.LiveStatus);

    /// <summary>Newest first.</summary>
    public RowCollection<AttemptViewModel> Attempts { get; } = [];

    public bool ShowNoAttempts => _row is not null && _detail is not null && Attempts.Count == 0;

    /// <summary>The item's state changes, one per line, oldest first.</summary>
    public string LogText { get; private set; } = string.Empty;

    /// <summary>The latest run's raw yt-dlp output.</summary>
    public string OutputText { get; private set; } = string.Empty;

    public bool HasOutput => OutputText.Length > 0;

    /// <summary>The last fetch of the item's detail (for tests).</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    private void OnSelectionChanged()
    {
        var row = _queue.SelectedItems is [var one] ? one : null;
        if (ReferenceEquals(row, _row))
        {
            OnPropertyChanged(nameof(PlaceholderText));
            return;
        }

        if (_row is not null)
        {
            _row.PropertyChanged -= OnRowChanged;
        }

        _row = row;
        _detail = null;
        _loadedVersion = null;
        _loading?.Cancel();
        BuildDetail();
        if (_row is not null)
        {
            _row.PropertyChanged += OnRowChanged;
            Reload();
        }

        OnPropertyChanged(string.Empty);
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Progress changes the row often; the detail only changes with the item itself (its state, error, file).
        OnPropertyChanged(string.Empty);
        if (_row is not null && _row.Item.UpdatedAt != _loadedVersion)
        {
            Reload();
        }
    }

    private void Reload()
    {
        var row = _row!;
        _loadedVersion = row.Item.UpdatedAt;
        _loading?.Cancel();
        _loading = new CancellationTokenSource();
        Loading = LoadAsync(row, _loading.Token);
    }

    private async Task LoadAsync(QueueItemViewModel row, CancellationToken cancellationToken)
    {
        if (_session.Store.Client is not { } client)
        {
            return;
        }

        try
        {
            var detail = await client.GetItemAsync(row.Id, cancellationToken);
            if (cancellationToken.IsCancellationRequested || !ReferenceEquals(row, _row))
            {
                return;
            }

            _detail = detail;
            BuildDetail();
            OnPropertyChanged(string.Empty);
        }
        catch (Exception ex) when (ex is EngineApiException or HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            // Removed meanwhile, or the engine is gone: the general tab still shows what the queue knows.
        }
    }

    private void BuildDetail()
    {
        var detail = _detail;
        if (detail is null)
        {
            Attempts.ReplaceAll([]);
            LogText = string.Empty;
            OutputText = string.Empty;
            return;
        }

        var latest = detail.Attempts.Count == 0 ? 0 : detail.Attempts.Max(a => a.Number);
        Attempts.ReplaceAll(detail.Attempts.OrderByDescending(a => a.Number).Select(a => ToViewModel(a, detail.Item, a.Number == latest)));

        var log = new StringBuilder();
        foreach (var e in detail.Events)
        {
            log.Append(_format.DateTimeWithSeconds(e.At)).Append("  ");
            if (e.FromState is { } from)
            {
                log.Append(ItemTexts.State(_localization, from)).Append(" → ");
            }

            var to = ItemTexts.State(_localization, e.ToState);
            log.Append(to);
            if (ItemTexts.Reason(_localization, e.Reason, detail.Item.Error, e.ExitCode) is { } reason && !string.Equals(reason, to, StringComparison.Ordinal))
            {
                log.Append(" (").Append(reason).Append(')');
            }

            log.AppendLine();
        }

        LogText = log.ToString().TrimEnd();
        OutputText = string.Join(Environment.NewLine, detail.OutputTail);
    }

    private AttemptViewModel ToViewModel(AttemptInfo attempt, ItemInfo item, bool isLatest)
    {
        var time = _format.DateTimeWithSeconds(attempt.StartedAt)
            + (attempt.EndedAt is { } ended ? " – " + _format.DateTimeWithSeconds(ended) : string.Empty);
        var result = attempt.EndState is { } state ? ItemTexts.State(_localization, state) : _localization[nameof(Strings.Attempt_Running)];
        if (attempt.ExitCode is { } exit)
        {
            result += " · " + _localization.Format(nameof(Strings.Attempt_ExitCode), exit);
        }

        var isFailure = attempt.EndReason?.StartsWith("error.", StringComparison.Ordinal) == true;

        // The item's error has the args of the latest failure; older ones only have their code.
        var message = attempt.EndState == ItemState.Completed
            ? null
            : ItemTexts.Reason(_localization, attempt.EndReason, isLatest ? item.Error : null, attempt.ExitCode);
        return new AttemptViewModel(
            _localization.Format(nameof(Strings.Attempt_Title), attempt.Number),
            time,
            result,
            message,
            string.Join(Environment.NewLine, attempt.OutputTail),
            isFailure);
    }
}
