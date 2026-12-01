using System.ComponentModel;
using System.Windows;
using YoutubeDownloadHelper.App.ViewModels;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>The watcher's Add/Edit dialog (PLAN.md §7.2). It closes with true once the watcher was saved.</summary>
public partial class WatcherEditorWindow : Window
{
    private readonly WatcherEditorViewModel _viewModel;

    public WatcherEditorWindow(WatcherEditorViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        viewModel.Completed += (_, _) =>
        {
            try
            {
                DialogResult = true;
            }
            catch (InvalidOperationException)
            {
                // Not shown as a dialog.
                Close();
            }
        };
        Loaded += async (_, _) =>
        {
            if (viewModel.IsNew)
            {
                UrlBox.Focus();
            }

            await viewModel.LoadAsync();
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _viewModel.Cancel();
        base.OnClosing(e);
    }
}
