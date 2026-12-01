using System.Windows;
using YoutubeDownloadHelper.App.ViewModels;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>
/// The first-run wizard (PLAN.md §7.2). Finish closes it; closing it any other way also counts as done, so it is not
/// shown again (everything it sets is in Settings).
/// </summary>
public partial class FirstRunWindow : Window
{
    public FirstRunWindow(FirstRunViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
        InitializeComponent();
        viewModel.Completed += (_, _) => Close();
        Closed += (_, _) =>
        {
            viewModel.MarkCompleted();
            viewModel.Dispose();
        };
    }

    /// <summary>Cancel closes the wizard; like any other way of closing it, that counts as done.</summary>
    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
