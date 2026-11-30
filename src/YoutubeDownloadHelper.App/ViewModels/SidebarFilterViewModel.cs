using CommunityToolkit.Mvvm.ComponentModel;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// A sidebar entry: a view of the queue with its name and how many items it has (PLAN.md §7.1). A watcher's entry is
/// named after the watcher and also counts its new items: those it queued since the user last looked at it.
/// </summary>
public sealed partial class SidebarFilterViewModel : ObservableObject
{
    private readonly LocalizationService _localization;
    private readonly string? _labelKey;
    private string _name;

    [ObservableProperty]
    private int _count;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewText))]
    [NotifyPropertyChangedFor(nameof(HasNew))]
    private int _newCount;

    /// <summary>A status entry, named by a string resource.</summary>
    public SidebarFilterViewModel(QueueFilter filter, string labelKey, LocalizationService localization)
        : this(filter, labelKey, string.Empty, localization)
    {
    }

    private SidebarFilterViewModel(QueueFilter filter, string? labelKey, string name, LocalizationService localization)
    {
        Filter = filter;
        _labelKey = labelKey;
        _name = name;
        _localization = localization;
    }

    /// <summary>A watcher's entry, named after it.</summary>
    public static SidebarFilterViewModel ForWatcher(WatcherFilter filter, string name, LocalizationService localization) =>
        new(filter, null, name, localization);

    public QueueFilter Filter { get; }

    /// <summary>The watcher of a watcher's entry; null for a status entry.</summary>
    public long? WatcherId => (Filter as WatcherFilter)?.WatcherId;

    public string Label => _labelKey is null ? _name : _localization[_labelKey];

    public bool HasNew => NewCount > 0;

    /// <summary>"3 new"; empty when there is nothing new.</summary>
    public string NewText => NewCount > 0 ? _localization.Format(nameof(Strings.Sidebar_NewCount), NewCount) : string.Empty;

    /// <summary>A watcher's entry is renamed (its title became known).</summary>
    public void Rename(string name)
    {
        if (!string.Equals(_name, name, StringComparison.Ordinal))
        {
            _name = name;
            OnPropertyChanged(nameof(Label));
        }
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(NewText));
    }
}
