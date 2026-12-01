using System.ComponentModel;
using System.Windows;
using YoutubeDownloadHelper.App.ViewModels;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>The Add dialog (PLAN.md §7.2). It closes once everything was added; closing it stops an Add in progress.</summary>
public partial class AddWindow : Window
{
    private readonly AddViewModel _viewModel;

    public AddWindow(AddViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        viewModel.Completed += (_, _) => Close();
        Loaded += async (_, _) =>
        {
            UrlBox.Focus();
            await viewModel.LoadAsync();
            UrlBox.CaretIndex = UrlBox.Text.Length;
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.AddCommand.IsRunning)
        {
            _viewModel.AddCancelCommand.Execute(null);
        }

        base.OnClosing(e);
    }
}
