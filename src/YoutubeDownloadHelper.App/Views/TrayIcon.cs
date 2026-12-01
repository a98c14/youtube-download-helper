using System.Windows.Input;
using YoutubeDownloadHelper.App.ViewModels;
using Forms = System.Windows.Forms;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>
/// The notification-area icon (PLAN.md §7.3), WinForms' <see cref="Forms.NotifyIcon"/> on the WPF thread. The menu's
/// texts are read from <see cref="TrayViewModel"/> each time it opens, so they follow the language and the queue.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly TrayViewModel _viewModel;
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _open;
    private readonly Forms.ToolStripMenuItem _pauseResume;
    private readonly Forms.ToolStripMenuItem _add;
    private readonly Forms.ToolStripMenuItem _exit;

    public TrayIcon(TrayViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        _open = Item(viewModel.OpenCommand);
        _open.Font = new System.Drawing.Font(_open.Font, System.Drawing.FontStyle.Bold);
        _pauseResume = Item(viewModel.PauseResumeCommand);
        _add = Item(viewModel.AddFromClipboardCommand);
        _exit = Item(viewModel.ExitCommand);

        var menu = new Forms.ContextMenuStrip();
        menu.Items.AddRange([_open, new Forms.ToolStripSeparator(), _pauseResume, _add, new Forms.ToolStripSeparator(), _exit]);
        menu.Opening += (_, _) => Refresh();

        _icon = new Forms.NotifyIcon
        {
            Icon = AppIcon(),
            Text = TrayViewModel.ToolTip,
            ContextMenuStrip = menu,
        };
        _icon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                viewModel.OpenCommand.Execute(null);
            }
        };
        Refresh();
    }

    public bool Visible
    {
        get => _icon.Visible;
        set => _icon.Visible = value;
    }

    /// <summary>The menu as it would open now: (text, enabled) per item (for tests).</summary>
    public IReadOnlyList<(string Text, bool Enabled)> MenuItems
    {
        get
        {
            Refresh();
            return [.. new[] { _open, _pauseResume, _add, _exit }.Select(i => (i.Text ?? string.Empty, i.Enabled))];
        }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
    }

    /// <summary>
    /// The app icon (Resources/AppIcon.ico, PLAN.md §9) at the notification area's size for the system DPI (16 px at
    /// 100 %, 20 at 125 %, 24 at 150 %, 32 at 200 %; the .ico has each). The red tile reads on light and dark taskbars,
    /// so there is no separate light variant.
    /// </summary>
    private static System.Drawing.Icon AppIcon()
    {
        using var stream = typeof(TrayIcon).Assembly.GetManifestResourceStream("YoutubeDownloadHelper.App.Resources.AppIcon.ico");
        return stream is null
            ? System.Drawing.SystemIcons.Application
            : new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    private static Forms.ToolStripMenuItem Item(ICommand command)
    {
        var item = new Forms.ToolStripMenuItem();
        item.Click += (_, _) =>
        {
            if (command.CanExecute(null))
            {
                command.Execute(null);
            }
        };
        return item;
    }

    private void Refresh()
    {
        _open.Text = _viewModel.OpenText;
        _pauseResume.Text = _viewModel.PauseResumeText;
        _pauseResume.Enabled = _viewModel.PauseResumeCommand.CanExecute(null);
        _add.Text = _viewModel.AddFromClipboardText;
        _add.Enabled = _viewModel.AddFromClipboardCommand.CanExecute(null);
        _exit.Text = _viewModel.ExitText;
    }
}
