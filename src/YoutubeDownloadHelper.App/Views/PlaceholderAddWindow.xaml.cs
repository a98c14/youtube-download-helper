using System.Windows;
using YoutubeDownloadHelper.App.ViewModels;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>The Add button's stand-in until the Add dialog (#53).</summary>
public partial class PlaceholderAddWindow : Window
{
    public PlaceholderAddWindow(PlaceholderAddViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
        InitializeComponent();
        viewModel.Completed += (_, _) => Close();
        Loaded += (_, _) => UrlBox.Focus();
    }
}
