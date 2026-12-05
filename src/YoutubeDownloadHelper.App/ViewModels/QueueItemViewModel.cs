using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Contracts.Queue;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// One row of the queue table (PLAN.md §7.1): an item of the queue or the history. The row stays the same object while
/// its item changes (progress, state, moves, and when it completes), so the table keeps its selection.
/// </summary>
public sealed class QueueItemViewModel : ObservableObject
{
    private readonly LocalizationService _localization;
    private readonly DisplayFormatter _format;

    public QueueItemViewModel(ItemInfo item, LocalizationService localization, DisplayFormatter format)
    {
        ArgumentNullException.ThrowIfNull(item);
        Item = item;
        _localization = localization;
        _format = format;
    }

    public ItemInfo Item { get; private set; }

    public long Id => Item.Id;

    public ItemState State => Item.State;

    /// <summary>In the queue (rather than the history): it has a place and can be moved.</summary>
    public bool InQueue => Item.Position > 0;

    public bool IsRunning => ItemCommands.IsRunning(State);

    /// <summary>Waiting for a retry, a login or a tool update.</summary>
    public bool IsWaiting => ItemCommands.IsWaiting(State);

    public bool CanPause => ItemCommands.CanPause(State);

    public bool CanResume => ItemCommands.CanResume(State);

    public bool CanRetry => ItemCommands.CanRetry(State);

    public bool HasFile => !string.IsNullOrEmpty(Item.FilePath);

    public bool HasError => Item.Error is not null && State is not (ItemState.Completed or ItemState.Skipped);

    /// <summary>The queue position; empty for history items.</summary>
    public string PositionText => InQueue ? Item.Position.ToString(CultureInfo.InvariantCulture) : string.Empty;

    /// <summary>The title, or the URL until it is known.</summary>
    public string Title => string.IsNullOrWhiteSpace(Item.Title) ? Item.Url : Item.Title;

    public string Channel => Item.Channel ?? string.Empty;

    public string StatusText => ItemTexts.State(_localization, _format, Item);

    /// <summary>The friendly error of a waiting or failed item (its tooltip); null otherwise.</summary>
    public string? ErrorText => HasError ? _localization.Localize(Item.Error!) : null;

    /// <summary>Download progress from 0 to 1; 1 when done; null when it is not known (e.g. a live stream).</summary>
    public double? Fraction => State switch
    {
        ItemState.Completed or ItemState.Skipped => 1,
        _ when Item.Progress is { } progress => progress.Fraction,
        _ when IsRunning => null,
        _ => 0,
    };

    /// <summary>The progress bar's value, 0 to 100.</summary>
    public double ProgressValue => (Fraction ?? 0) * 100;

    /// <summary>A running download whose progress is not known (no total, or post-processing).</summary>
    public bool IsProgressIndeterminate => IsRunning && (Fraction is null || State == ItemState.PostProcessing);

    public string ProgressText => IsProgressIndeterminate ? string.Empty : _format.Percent(Fraction ?? 0);

    /// <summary>The expected total while downloading, else the size estimate or the final size, in bytes.</summary>
    public long? SizeBytes => Item.Progress?.TotalBytes ?? Item.SizeBytes;

    public string SizeText => SizeBytes is { } size ? _format.Size(size) : string.Empty;

    /// <summary>The current download speed in bytes per second; null when not downloading.</summary>
    public double? Speed => IsRunning ? Item.Progress?.SpeedBytesPerSecond : null;

    public string SpeedText => Speed is { } speed ? _format.Speed(speed) : string.Empty;

    /// <summary>Seconds left; null when not downloading.</summary>
    public double? Eta => State == ItemState.Downloading ? Item.Progress?.EtaSeconds : null;

    public string EtaText => State == ItemState.Downloading && Item.Progress is { } ? _format.Eta(Eta) : string.Empty;

    public string PresetText => ItemTexts.Preset(_localization, Item.PresetId);

    public string AddedText => _format.DateTime(Item.CreatedAt);

    /// <summary>The Transcript column's icon (PLAN.md §5.8).</summary>
    public TranscriptIcon TranscriptIcon => TranscriptTexts.Icon(Item);

    /// <summary>The transcript state in words (the column's tooltip); null when none was asked for.</summary>
    public string? TranscriptText => TranscriptTexts.Text(_localization, Item);

    /// <summary>"Get transcript" applies.</summary>
    public bool CanGetTranscript => TranscriptTexts.CanGet(Item);

    /// <summary>The transcript is ready to open.</summary>
    public bool HasTranscript => TranscriptTexts.CanOpen(Item);

    /// <summary>Takes the item's new data; false (and nothing raised) when it is the same.</summary>
    public bool Update(ItemInfo item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Equals(item, Item))
        {
            return false;
        }

        Item = item;
        Refresh();
        return true;
    }

    /// <summary>Every text again (the item or the language changed).</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);
}
