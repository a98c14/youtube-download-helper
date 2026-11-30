using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Contracts.Queue;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// The tray icon and its menu (PLAN.md §7.3): Open, Pause all / Resume all, Add from clipboard, Exit. A double click on
/// the icon is Open.
/// </summary>
public sealed partial class TrayViewModel : ObservableObject
{
    private readonly EngineSession _session;
    private readonly LocalizationService _localization;
    private readonly QueueViewModel _queue;
    private readonly IAddItemsDialog _addDialog;
    private readonly AppEvents _events;

    public TrayViewModel(EngineSession session, LocalizationService localization, QueueViewModel queue, IAddItemsDialog addDialog, AppEvents events)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(localization);
        _session = session;
        _localization = localization;
        _queue = queue;
        _addDialog = addDialog;
        _events = events;
        ((INotifyCollectionChanged)session.Store.Blocks).CollectionChanged += (_, _) => Refresh();
        session.PropertyChanged += (_, _) => Refresh();
        localization.LanguageChanged += (_, _) => Refresh();
    }

    /// <summary>The icon's tooltip.</summary>
    public static string ToolTip => AppIdentity.DisplayName;

    public bool IsConnected => _session.Status == EngineConnectionStatus.Connected;

    /// <summary>The user paused the queue: the menu offers Resume all.</summary>
    public bool IsPaused => _session.Store.Blocks.Contains(QueueBlock.PausedByUser);

    public string OpenText => _localization[nameof(Strings.Tray_Open)];

    public string PauseResumeText => _localization[IsPaused ? nameof(Strings.Tray_ResumeAll) : nameof(Strings.Tray_PauseAll)];

    public string AddFromClipboardText => _localization[nameof(Strings.Tray_AddFromClipboard)];

    public string ExitText => _localization[nameof(Strings.Tray_Exit)];

    [RelayCommand]
    private void Open() => _events.RequestShowWindow();

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private Task PauseResumeAsync() => IsPaused ? _queue.ResumeQueueCommand.ExecuteAsync(null) : _queue.PauseQueueCommand.ExecuteAsync(null);

    /// <summary>The main window in front, then the Add dialog, which takes the clipboard's YouTube URLs.</summary>
    [RelayCommand(CanExecute = nameof(IsConnected))]
    private void AddFromClipboard()
    {
        _events.RequestShowWindow();
        _addDialog.Show();
    }

    [RelayCommand]
    private void Exit() => _events.RequestExit();

    private void Refresh()
    {
        OnPropertyChanged(string.Empty);
        PauseResumeCommand.NotifyCanExecuteChanged();
        AddFromClipboardCommand.NotifyCanExecuteChanged();
    }
}
