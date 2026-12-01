using System.Windows;
using System.Windows.Input;
using YoutubeDownloadHelper.App.ViewModels;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>The Watchers window (PLAN.md §7.2). Double-clicking a watcher edits it; Show its videos closes the window.</summary>
public partial class WatchersWindow : Window
{
    private readonly WatchersViewModel _viewModel;

    public WatchersWindow(WatchersViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        viewModel.ItemsShown += (_, _) => Close();
        WatcherList.MouseDoubleClick += OnDoubleClick;
        Closed += (_, _) => viewModel.Detach();
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.EditCommand.CanExecute(null))
        {
            _viewModel.EditCommand.Execute(null);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
