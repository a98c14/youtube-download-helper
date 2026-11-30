using System.Windows;
using YoutubeDownloadHelper.App.ViewModels;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>The playlist/channel picker (PLAN.md §7.2): confirming closes it with <c>DialogResult = true</c>.</summary>
public partial class PlaylistPickerWindow : Window
{
    public PlaylistPickerWindow(PlaylistPickerViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
        InitializeComponent();
        viewModel.Confirmed += (_, _) => DialogResult = true;
    }
}
