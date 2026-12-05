using System.Globalization;
using YoutubeDownloadHelper.Contracts.Queue;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>The queue table's columns (PLAN.md §7.1), in their default order. The names are stored in <c>app.json</c>.</summary>
public enum QueueColumn
{
    Position,
    Title,
    Channel,
    Status,
    Progress,
    Size,
    Speed,
    Eta,
    Preset,
    Added,

    /// <summary>Hidden by default (PLAN.md §5.8).</summary>
    Transcript,
}

/// <summary>How the queue table sorts its rows.</summary>
public static class QueueSort
{
    /// <summary>
    /// The order for a column, ascending. Ties (and the <see cref="QueueColumn.Position"/> column) fall back to the
    /// queue order, with the history after the queue, newest first.
    /// </summary>
    public static Comparison<QueueItemViewModel> For(QueueColumn column, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        var text = StringComparer.Create(culture, ignoreCase: true);
        Comparison<QueueItemViewModel> primary = column switch
        {
            QueueColumn.Title => (a, b) => text.Compare(a.Title, b.Title),
            QueueColumn.Channel => (a, b) => text.Compare(a.Channel, b.Channel),
            QueueColumn.Status => (a, b) => StateRank(a.State).CompareTo(StateRank(b.State)),
            QueueColumn.Progress => (a, b) => Nullable.Compare(a.Fraction, b.Fraction),
            QueueColumn.Size => (a, b) => Nullable.Compare(a.SizeBytes, b.SizeBytes),
            QueueColumn.Speed => (a, b) => Nullable.Compare(a.Speed, b.Speed),

            // Unknown is the longest.
            QueueColumn.Eta => (a, b) => (a.Eta ?? double.MaxValue).CompareTo(b.Eta ?? double.MaxValue),
            QueueColumn.Preset => (a, b) => text.Compare(a.PresetText, b.PresetText),
            QueueColumn.Added => (a, b) => a.Item.CreatedAt.CompareTo(b.Item.CreatedAt),
            QueueColumn.Transcript => (a, b) => a.TranscriptIcon.CompareTo(b.TranscriptIcon),
            _ => (_, _) => 0,
        };

        return (a, b) =>
        {
            var result = primary(a, b);
            return result != 0 ? result : QueueOrder(a, b);
        };
    }

    /// <summary>The queue by position, then the history newest first.</summary>
    public static int QueueOrder(QueueItemViewModel a, QueueItemViewModel b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.InQueue != b.InQueue)
        {
            return a.InQueue ? -1 : 1;
        }

        if (a.InQueue)
        {
            var byPosition = a.Item.Position.CompareTo(b.Item.Position);
            return byPosition != 0 ? byPosition : a.Id.CompareTo(b.Id);
        }

        var byTime = b.Item.UpdatedAt.CompareTo(a.Item.UpdatedAt);
        return byTime != 0 ? byTime : b.Id.CompareTo(a.Id);
    }

    /// <summary>The Status column's order: what needs attention or runs first, done last.</summary>
    private static int StateRank(ItemState state) => state switch
    {
        ItemState.Downloading => 0,
        ItemState.PostProcessing => 1,
        ItemState.Resolving => 2,
        ItemState.Recording => 3,
        ItemState.Queued => 4,
        ItemState.Added => 5,
        ItemState.WaitingRetry => 6,
        ItemState.WaitingAuth => 7,
        ItemState.WaitingToolFix => 8,
        ItemState.WaitingForStream => 9,
        ItemState.Paused => 10,
        ItemState.Failed => 11,
        ItemState.Completed => 12,
        ItemState.Skipped => 13,
        _ => 14,
    };
}
