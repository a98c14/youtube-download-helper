using System.Collections.Specialized;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Contracts.Queue;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>A queue block as a banner above the table (PLAN.md §7.1): why downloads stopped, dismissible.</summary>
public sealed partial class BlockBannerViewModel : ObservableObject
{
    private readonly LocalizationService _localization;
    private readonly Action<BlockBannerViewModel> _dismiss;

    public BlockBannerViewModel(QueueBlock block, LocalizationService localization, Action<BlockBannerViewModel> dismiss, ICommand resumeAll)
    {
        Block = block;
        _localization = localization;
        _dismiss = dismiss;
        ResumeAllCommand = resumeAll;
    }

    public QueueBlock Block { get; }

    /// <summary>The engine's text for the block (<c>queue.block.*</c>), or the app's for the user's own pause.</summary>
    public string Text => Block switch
    {
        QueueBlock.PausedByUser => _localization[nameof(Strings.Block_PausedByUser)],
        QueueBlock.DiskFull => _localization["queue.block.diskFull"],
        QueueBlock.WaitingForNetwork => _localization["queue.block.waitingForNetwork"],
        QueueBlock.ToolsMissing => _localization["queue.block.toolsMissing"],
        _ => Block.ToString(),
    };

    /// <summary>The user paused the queue: the banner offers to resume it.</summary>
    public bool CanResumeAll => Block == QueueBlock.PausedByUser;

    /// <summary>A disk-full, network or tools banner is a warning; the user's own pause is information.</summary>
    public bool IsWarning => Block != QueueBlock.PausedByUser;

    public ICommand ResumeAllCommand { get; }

    [RelayCommand]
    private void Dismiss() => _dismiss(this);

    public void Refresh() => OnPropertyChanged(nameof(Text));
}

/// <summary>
/// The queue blocks (<see cref="Client.Store.EngineStore.Blocks"/>) as banners. A dismissed banner stays hidden until
/// its block is lifted; when it is raised again, it shows again.
/// </summary>
public sealed class BlockBannersViewModel
{
    private readonly EngineSession _session;
    private readonly LocalizationService _localization;
    private readonly ICommand _resumeAll;
    private readonly HashSet<QueueBlock> _dismissed = [];

    public BlockBannersViewModel(EngineSession session, LocalizationService localization, ICommand resumeAll)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _localization = localization;
        _resumeAll = resumeAll;
        ((INotifyCollectionChanged)session.Store.Blocks).CollectionChanged += (_, _) => Sync();
        _localization.LanguageChanged += (_, _) =>
        {
            foreach (var banner in Banners)
            {
                banner.Refresh();
            }
        };
        Sync();
    }

    public RowCollection<BlockBannerViewModel> Banners { get; } = [];

    private void Sync()
    {
        var blocks = _session.Store.Blocks.ToList();
        _dismissed.IntersectWith(blocks);
        var shown = blocks.Where(b => !_dismissed.Contains(b)).ToList();
        if (shown.SequenceEqual(Banners.Select(b => b.Block)))
        {
            return;
        }

        Banners.ReplaceAll([.. shown.Select(b => Banners.FirstOrDefault(x => x.Block == b)
            ?? new BlockBannerViewModel(b, _localization, Dismiss, _resumeAll))]);
    }

    private void Dismiss(BlockBannerViewModel banner)
    {
        _dismissed.Add(banner.Block);
        Sync();
    }
}
