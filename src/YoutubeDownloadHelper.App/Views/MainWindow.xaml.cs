using System.ComponentModel;
using System.Windows;
using YoutubeDownloadHelper.App.ViewModels;

namespace YoutubeDownloadHelper.App.Views;

public partial class MainWindow : Window
{
    public MainWindow(MainWindowViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
    }

    /// <summary>The window was asked to close (until #54 adds the tray, closing is the app's Exit).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Set once the app is exiting, so the window really closes.</summary>
    public bool AllowClose { get; set; }

    /// <summary>Shows the window in front: for a second launch of the app (PLAN.md §7.4).</summary>
    public void BringToFront()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();

        // Activate alone may only flash the taskbar button when another app is in front.
        Topmost = true;
        Topmost = false;
        Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!AllowClose)
        {
            e.Cancel = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        base.OnClosing(e);
    }
}
