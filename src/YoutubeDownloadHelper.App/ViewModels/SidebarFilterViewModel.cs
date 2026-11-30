using CommunityToolkit.Mvvm.ComponentModel;
using YoutubeDownloadHelper.App.Services;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>A sidebar entry: a view of the queue with its name and how many items it has (PLAN.md §7.1).</summary>
public sealed partial class SidebarFilterViewModel : ObservableObject
{
    private readonly LocalizationService _localization;
    private readonly string _labelKey;

    [ObservableProperty]
    private int _count;

    public SidebarFilterViewModel(QueueFilter filter, string labelKey, LocalizationService localization)
    {
        Filter = filter;
        _labelKey = labelKey;
        _localization = localization;
    }

    public QueueFilter Filter { get; }

    public string Label => _localization[_labelKey];

    public void Refresh() => OnPropertyChanged(nameof(Label));
}
