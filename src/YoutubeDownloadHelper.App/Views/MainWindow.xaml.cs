using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.ViewModels;

namespace YoutubeDownloadHelper.App.Views;

public partial class MainWindow : Window
{
    private const string DragFormat = "YoutubeDownloadHelper.QueueRows";

    private readonly MainWindowViewModel _viewModel;
    private readonly AppPreferencesStore _preferences;
    private readonly DispatcherTimer _saveColumns;
    private readonly IReadOnlyList<ColumnPreference> _defaultColumns;
    private Point? _dragStart;
    private DataGridRow? _pendingClick;
    private InsertionAdorner? _insertion;

    public MainWindow(MainWindowViewModel viewModel, AppPreferencesStore preferences)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        _preferences = preferences;
        DataContext = viewModel;
        InitializeComponent();

        _defaultColumns = ColumnLayout.Capture(QueueGrid);
        ColumnLayout.Apply(QueueGrid, preferences.Load().QueueColumns);
        _saveColumns = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveColumns.Tick += (_, _) => SaveColumns();
        var width = DependencyPropertyDescriptor.FromProperty(DataGridColumn.WidthProperty, typeof(DataGridColumn));
        foreach (var column in QueueGrid.Columns)
        {
            width.AddValueChanged(column, (_, _) => ScheduleColumnSave());
        }

        QueueGrid.ColumnReordered += (_, _) => ScheduleColumnSave();
        QueueGrid.ColumnHeaderStyle = ColumnHeaderStyle();
        QueueGrid.Sorting += OnSorting;
        QueueGrid.SelectionChanged += (_, _) => _viewModel.Queue.Select(QueueGrid.SelectedItems.OfType<QueueItemViewModel>());
        QueueGrid.MouseDoubleClick += OnRowDoubleClick;
        QueueGrid.PreviewMouseLeftButtonDown += OnGridMouseDown;
        QueueGrid.PreviewMouseLeftButtonUp += OnGridMouseUp;
        QueueGrid.PreviewMouseMove += OnGridMouseMove;
        QueueGrid.DragOver += OnGridDragOver;
        QueueGrid.DragLeave += (_, _) => HideInsertion();
        QueueGrid.Drop += OnGridDrop;
        ShowSortDirection();
    }

    /// <summary>The window was asked to close: the app hides it in the tray, or exits when close-to-tray is off.</summary>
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

    /// <summary>Writes the queue table's columns to <c>app.json</c> now (also done a second after each change).</summary>
    public void SaveColumns()
    {
        _saveColumns.Stop();
        var columns = ColumnLayout.Capture(QueueGrid);
        _preferences.Update(p => p with { QueueColumns = columns });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        SaveColumns();
        if (!AllowClose)
        {
            e.Cancel = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        base.OnClosing(e);
    }

    private static T? FindAncestor<T>(DependencyObject? from)
        where T : DependencyObject
    {
        while (from is not null and not T)
        {
            from = from is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(from) : LogicalTreeHelper.GetParent(from);
        }

        return from as T;
    }

    private void ScheduleColumnSave()
    {
        _saveColumns.Stop();
        _saveColumns.Start();
    }

    /// <summary>The header's menu is the column chooser (and the default layout).</summary>
    private Style ColumnHeaderStyle()
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            foreach (var column in QueueGrid.Columns.OrderBy(c => c.DisplayIndex))
            {
                var item = new MenuItem
                {
                    Header = column.Header,
                    IsCheckable = true,
                    IsChecked = column.Visibility == Visibility.Visible,

                    // The last visible column stays.
                    IsEnabled = column.Visibility != Visibility.Visible || QueueGrid.Columns.Count(c => c.Visibility == Visibility.Visible) > 1,
                };
                item.Click += (_, _) =>
                {
                    column.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed;
                    SaveColumns();
                };
                menu.Items.Add(item);
            }

            menu.Items.Add(new Separator());
            var reset = new MenuItem { Header = LocExtension.Source[nameof(Strings.Columns_Reset)] };
            reset.Click += (_, _) =>
            {
                ColumnLayout.Apply(QueueGrid, _defaultColumns);
                SaveColumns();
            };
            menu.Items.Add(reset);
        };

        var style = new Style(typeof(DataGridColumnHeader), TryFindResource("DefaultDataGridColumnHeaderStyle") as Style);
        style.Setters.Add(new Setter(ContextMenuProperty, menu));
        return style;
    }

    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (Enum.TryParse<QueueColumn>(e.Column.SortMemberPath, out var column))
        {
            _viewModel.Queue.SortBy(column);
            ShowSortDirection();
        }
    }

    private void ShowSortDirection()
    {
        var key = _viewModel.Queue.SortColumn.ToString();
        foreach (var column in QueueGrid.Columns)
        {
            column.SortDirection = string.Equals(column.SortMemberPath, key, StringComparison.Ordinal)
                ? (_viewModel.Queue.SortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending)
                : null;
        }
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject) is not null
            && _viewModel.Queue.OpenFileCommand.CanExecute(null))
        {
            _viewModel.Queue.OpenFileCommand.Execute(null);
        }
    }

    // Drag to reorder (PLAN.md §7.1). A press on a row that is already selected keeps the selection, so several rows
    // can be dragged; without a drag, the release selects just that row, as a click would have.
    private void OnGridMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _pendingClick = null;
        var row = FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject);
        if (row is null || FindAncestor<ScrollBar>(e.OriginalSource as DependencyObject) is not null)
        {
            return;
        }

        _dragStart = e.GetPosition(QueueGrid);
        if (row.IsSelected && Keyboard.Modifiers == ModifierKeys.None && QueueGrid.SelectedItems.Count > 1)
        {
            _pendingClick = row;
            e.Handled = true;
        }
    }

    private void OnGridMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_pendingClick is { } row)
        {
            QueueGrid.SelectedItems.Clear();
            row.IsSelected = true;
            row.Focus();
        }

        _pendingClick = null;
        _dragStart = null;
    }

    private void OnGridMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var delta = e.GetPosition(QueueGrid) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _dragStart = null;
        _pendingClick = null;
        var rows = QueueGrid.SelectedItems.OfType<QueueItemViewModel>().ToList();
        if (!_viewModel.Queue.CanMove(rows))
        {
            return;
        }

        try
        {
            DragDrop.DoDragDrop(QueueGrid, new DataObject(DragFormat, rows), DragDropEffects.Move);
        }
        finally
        {
            HideInsertion();
        }
    }

    private void OnGridDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(DragFormat))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = DragDropEffects.Move;
        AutoScroll(e.GetPosition(QueueGrid));
        var (row, after) = DropTarget(e);
        ShowInsertion(row, after);
    }

    private async void OnGridDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        HideInsertion();
        if (e.Data.GetData(DragFormat) is not List<QueueItemViewModel> rows)
        {
            return;
        }

        var (row, after) = DropTarget(e);
        await _viewModel.Queue.MoveAsync(rows, row?.Item as QueueItemViewModel, after);
    }

    /// <summary>The row under the pointer, and whether the drop goes below it; no row means the end.</summary>
    private (DataGridRow? Row, bool After) DropTarget(DragEventArgs e)
    {
        var row = FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject);
        if (row is null)
        {
            return (null, true);
        }

        return (row, e.GetPosition(row).Y > row.ActualHeight / 2);
    }

    private void AutoScroll(Point position)
    {
        if (FindDescendant<ScrollViewer>(QueueGrid) is not { } scroll)
        {
            return;
        }

        const double edge = 24;
        if (position.Y < edge + 28)
        {
            scroll.LineUp();
        }
        else if (position.Y > QueueGrid.ActualHeight - edge)
        {
            scroll.LineDown();
        }
    }

    private static T? FindDescendant<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as T ?? FindDescendant<T>(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private void ShowInsertion(DataGridRow? row, bool after)
    {
        var layer = AdornerLayer.GetAdornerLayer(QueueGrid);
        if (layer is null)
        {
            return;
        }

        if (_insertion is null)
        {
            _insertion = new InsertionAdorner(QueueGrid);
            layer.Add(_insertion);
        }

        double y;
        if (row is null)
        {
            var last = QueueGrid.Items.Count == 0 ? null : QueueGrid.ItemContainerGenerator.ContainerFromIndex(QueueGrid.Items.Count - 1) as DataGridRow;
            y = last is { IsVisible: true } ? last.TranslatePoint(new Point(0, last.ActualHeight), QueueGrid).Y : QueueGrid.ActualHeight - 2;
        }
        else
        {
            y = row.TranslatePoint(new Point(0, after ? row.ActualHeight : 0), QueueGrid).Y;
        }

        _insertion.Y = y;
    }

    private void HideInsertion()
    {
        if (_insertion is not null)
        {
            AdornerLayer.GetAdornerLayer(QueueGrid)?.Remove(_insertion);
            _insertion = null;
        }
    }

    /// <summary>Where dragged rows will go: a line between two rows.</summary>
    private sealed class InsertionAdorner(UIElement adorned) : Adorner(adorned)
    {
        private double _y;

        public double Y
        {
            get => _y;
            set
            {
                _y = value;
                InvalidateVisual();
            }
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            ArgumentNullException.ThrowIfNull(drawingContext);
            var brush = TryFindResource("AccentFillColorDefaultBrush") as Brush ?? SystemColors.HighlightBrush;
            drawingContext.DrawRectangle(brush, null, new Rect(0, Math.Max(_y - 1, 0), AdornedElement.RenderSize.Width, 2));
        }
    }

}
