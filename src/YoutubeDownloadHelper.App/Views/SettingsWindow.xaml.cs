using System.Windows;
using YoutubeDownloadHelper.App.ViewModels;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>The Settings window (PLAN.md §7.2). It reads the settings when it opens and closes after OK saved them.</summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow(SettingsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
        InitializeComponent();
        viewModel.Completed += (_, _) => Close();
        Loaded += async (_, _) => await viewModel.LoadAsync();
        Closed += (_, _) => viewModel.Dispose();
    }
}
