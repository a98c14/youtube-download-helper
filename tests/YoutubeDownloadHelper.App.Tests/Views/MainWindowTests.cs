using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.Views;

namespace YoutubeDownloadHelper.App.Tests.Views;

/// <summary>The main window's table: its columns follow PLAN.md §7.1, and their layout is kept in <c>app.json</c>.</summary>
[Collection(ViewTests.Collection)]
public sealed class MainWindowTests
{
    [Fact]
    public async Task The_table_has_the_planned_columns_sorted_by_queue_order()
    {
        await using var shell = new ShellHarness();
        OnStaThread(() => WithWindow(shell, window =>
        {
            var grid = (DataGrid)window.FindName("QueueGrid");
            Assert.Equal(
                ["Position", "Title", "Channel", "Status", "Progress", "Size", "Speed", "Eta", "Preset", "Added", "Transcript"],
                grid.Columns.Select(c => c.SortMemberPath));
            Assert.Equal(["#", "Başlık", "Kanal", "Durum", "İlerleme", "Boyut", "Hız", "Kalan", "Kalite", "Eklenme", "Transkript"], grid.Columns.Select(c => c.Header));

            // The Transcript column is off until chosen (PLAN.md §5.8).
            Assert.Equal(["Transcript"], grid.Columns.Where(c => c.Visibility != Visibility.Visible).Select(c => c.SortMemberPath));
            Assert.Equal(ListSortDirection.Ascending, grid.Columns[0].SortDirection);
            Assert.Equal(DataGridSelectionMode.Extended, grid.SelectionMode);
            Assert.True(grid.EnableRowVirtualization);
            Assert.True(VirtualizingPanel.GetIsVirtualizing(grid));
            Assert.Same(shell.Queue.Rows, grid.ItemsSource);
        }));
    }

    [Fact]
    public async Task Column_widths_order_and_visibility_are_saved_and_restored()
    {
        await using var shell = new ShellHarness();
        OnStaThread(() =>
        {
            WithWindow(shell, window =>
            {
                var grid = (DataGrid)window.FindName("QueueGrid");
                grid.Columns[2].Width = new DataGridLength(222);
                grid.Columns[5].Visibility = Visibility.Collapsed;
                grid.Columns[9].DisplayIndex = 0;
                window.SaveColumns();
            });

            var saved = shell.Preferences.Load().QueueColumns!;
            Assert.Equal(11, saved.Count);
            Assert.Equal(222, saved.Single(c => c.Key == "Channel").Width);
            Assert.False(saved.Single(c => c.Key == "Size").Visible);
            Assert.Equal(0, saved.Single(c => c.Key == "Added").DisplayIndex);
            Assert.True(saved.Single(c => c.Key == "Title").Star);

            WithWindow(shell, window =>
            {
                var grid = (DataGrid)window.FindName("QueueGrid");
                Assert.Equal(222, grid.Columns[2].Width.Value);
                Assert.Equal(Visibility.Collapsed, grid.Columns[5].Visibility);
                Assert.Equal(0, grid.Columns[9].DisplayIndex);
                Assert.True(grid.Columns[1].Width.IsStar);
            });
        });
    }

    [Fact]
    public void A_damaged_or_old_layout_cannot_hide_every_column_or_break_the_order()
    {
        OnStaThread(() =>
        {
            var grid = new DataGrid();
            foreach (var key in new[] { "A", "B", "C" })
            {
                grid.Columns.Add(new DataGridTextColumn { SortMemberPath = key, MinWidth = 40, Width = 100 });
            }

            ColumnLayout.Apply(grid,
            [
                new ColumnPreference("C", 5, false, 0),
                new ColumnPreference("A", double.NaN, false, 7),
                new ColumnPreference("Gone", 100, true, 1),
                new ColumnPreference("B", 100, false, 3),
                new ColumnPreference("C", 300, true, 2),
            ]);

            Assert.Equal(40, grid.Columns[2].Width.Value);
            Assert.Equal(100, grid.Columns[0].Width.Value);
            Assert.Equal(Visibility.Visible, grid.Columns[0].Visibility);
            Assert.Equal([2, 1, 0], grid.Columns.Select(c => c.DisplayIndex));
        });
    }

    [Fact]
    public void The_language_and_the_columns_are_kept_apart_in_app_json()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"İndirgeç ılık {Guid.NewGuid():N}");
        try
        {
            var store = new AppPreferencesStore(Path.Combine(folder, "app.json"));
            Assert.True(store.Update(p => p with { QueueColumns = [new ColumnPreference("Title", 1, true, 0, Star: true)] }));
            Assert.True(store.Update(p => p with { UiLanguage = Contracts.Settings.UiLanguages.English }));

            var loaded = store.Load();
            Assert.Equal(Contracts.Settings.UiLanguages.English, loaded.UiLanguage);
            Assert.Equal([new ColumnPreference("Title", 1, true, 0, Star: true)], loaded.QueueColumns);
            Assert.Equal(new AppPreferences(Contracts.Settings.UiLanguages.English, [new ColumnPreference("Title", 1, true, 0, true)]), loaded);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    internal static void WithWindow(ShellHarness shell, Action<MainWindow> test)
    {
        LocExtension.Source = shell.Localization;
        var window = new MainWindow(shell.ViewModel, shell.Preferences);
        try
        {
            test(window);
        }
        finally
        {
            window.AllowClose = true;
            window.Close();
        }
    }

    internal static void OnStaThread(Action test)
    {
        AppTheme.EnsureLoaded();
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
