using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shapes;
using YoutubeDownloadHelper.App.ViewModels;
using Forms = System.Windows.Forms;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>
/// The notification-area icon (PLAN.md §7.3), WinForms' <see cref="Forms.NotifyIcon"/> on the WPF thread. Its menu is a
/// WPF <see cref="ContextMenu"/> (#105), so it has the app's Aero look and the Icons.xaml icons like the queue's menu.
/// The menu's texts are read from <see cref="TrayViewModel"/> each time it opens, so they follow the language and the
/// queue.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly TrayViewModel _viewModel;
    private readonly Forms.NotifyIcon _icon;
    private readonly TrayItem _open;
    private readonly TrayItem _pauseResume;
    private readonly TrayItem _add;
    private readonly TrayItem _exit;
    private ContextMenu? _menu;

    public TrayIcon(TrayViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        _open = new TrayItem(viewModel.OpenCommand, () => viewModel.OpenText, Icon: null, IconBrush: null);
        _pauseResume = new TrayItem(viewModel.PauseResumeCommand, () => viewModel.PauseResumeText,
            () => viewModel.IsPaused ? "IconResume" : "IconPause", () => viewModel.IsPaused ? "SuccessBrush" : "IconPauseBrush");
        _add = new TrayItem(viewModel.AddFromClipboardCommand, () => viewModel.AddFromClipboardText, () => "IconAdd", IconBrush: null);
        _exit = new TrayItem(viewModel.ExitCommand, () => viewModel.ExitText, () => "IconClose", IconBrush: null);

        _icon = new Forms.NotifyIcon
        {
            Icon = AppIcon(),
            Text = TrayViewModel.ToolTip,
        };
        _icon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                viewModel.OpenCommand.Execute(null);
            }
        };
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Right)
            {
                ShowMenu();
            }
        };
    }

    public bool Visible
    {
        get => _icon.Visible;
        set => _icon.Visible = value;
    }

    /// <summary>The menu as it would open now: (text, enabled) per item (for tests).</summary>
    public IReadOnlyList<(string Text, bool Enabled)> MenuItems =>
        [.. new[] { _open, _pauseResume, _add, _exit }.Select(i => (i.Text(), i.Command.CanExecute(null)))];

    public void Dispose()
    {
        if (_menu is not null)
        {
            _menu.IsOpen = false;
        }

        _icon.Visible = false;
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

    /// <summary>
    /// Opens the menu at the mouse. A menu opened from the notification area only closes on a click elsewhere once its
    /// window is the foreground window.
    /// </summary>
    private void ShowMenu()
    {
        _menu ??= CreateMenu();
        foreach (var item in new[] { _open, _pauseResume, _add, _exit })
        {
            item.Refresh();
        }

        _menu.Placement = PlacementMode.MousePoint;
        _menu.IsOpen = true;
        if (PresentationSource.FromVisual(_menu) is HwndSource source)
        {
            SetForegroundWindow(source.Handle);
        }
    }

    private ContextMenu CreateMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(_open.Create());
        _open.MenuItem!.FontWeight = FontWeights.Bold;
        menu.Items.Add(new Separator());
        menu.Items.Add(_pauseResume.Create());
        menu.Items.Add(_add.Create());
        menu.Items.Add(new Separator());
        menu.Items.Add(_exit.Create());
        return menu;
    }

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    /// <summary>One menu item: its command, text and icon (an <c>Icon*</c> geometry and brush key from the theme).</summary>
    private sealed record TrayItem(ICommand Command, Func<string> Text, Func<string>? Icon, Func<string>? IconBrush)
    {
        public MenuItem? MenuItem { get; private set; }

        private Path? IconPath { get; set; }

        public MenuItem Create()
        {
            MenuItem = new MenuItem();
            MenuItem.Click += (_, _) =>
            {
                if (Command.CanExecute(null))
                {
                    Command.Execute(null);
                }
            };
            if (Icon is not null)
            {
                IconPath = new Path();
                IconPath.SetResourceReference(FrameworkElement.StyleProperty, "MenuIcon");
                MenuItem.Icon = IconPath;
            }

            return MenuItem;
        }

        public void Refresh()
        {
            if (MenuItem is null)
            {
                return;
            }

            MenuItem.Header = Text();
            MenuItem.IsEnabled = Command.CanExecute(null);
            if (IconPath is not null && Icon is not null)
            {
                IconPath.SetResourceReference(Path.DataProperty, Icon());
                if (IconBrush is null)
                {
                    IconPath.ClearValue(Shape.StrokeProperty);
                }
                else
                {
                    IconPath.SetResourceReference(Shape.StrokeProperty, IconBrush());
                }
            }
        }
    }
}
