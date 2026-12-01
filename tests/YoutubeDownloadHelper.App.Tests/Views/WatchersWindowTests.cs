using System.Windows;
using System.Windows.Controls;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.App.Views;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Watchers;
using static YoutubeDownloadHelper.App.Tests.Fakes.TestWatchers;
using static YoutubeDownloadHelper.App.Tests.Views.AddWindowTests;

namespace YoutubeDownloadHelper.App.Tests.Views;

/// <summary>The sidebar's watchers section, the Watchers window and the editor render without binding errors.</summary>
[Collection(ViewTests.Collection)]
public sealed class WatchersWindowTests
{
    [Fact]
    public async Task The_sidebar_lists_the_watchers_and_selecting_one_filters_the_queue()
    {
        await using var shell = new ShellHarness();
        shell.Engine.Watchers = [Watcher(1, "Kanal A"), Watcher(2, "Kanal B")];
        shell.Engine.Items = [TestItems.Item(1, ItemState.Queued, 1) with { WatcherId = 1 }, TestItems.Item(2, ItemState.Queued, 2)];
        await shell.StartAndWaitAsync();
        await shell.Until(() => shell.Queue.WatcherFilters.Count == 2 && shell.Queue.TotalCount == 2);

        var errors = BindingErrors.Record(() => MainWindowTests.OnStaThread(() => MainWindowTests.WithWindow(shell, window =>
        {
            window.ShowActivated = false;
            window.Left = -20000;
            window.Top = -20000;
            window.Show();
            window.UpdateLayout();

            var statuses = (ListBox)window.FindName("StatusFilters");
            var watchers = (ListBox)window.FindName("WatcherFilters");
            Assert.Equal(Visibility.Visible, watchers.Visibility);
            Assert.Equal(2, watchers.Items.Count);
            Assert.Contains(Descendants<TextBlock>(watchers), t => t.Text == "1 yeni");

            watchers.SelectedIndex = 0;
            window.UpdateLayout();
            Assert.Same(shell.Queue.WatcherFilters[0], shell.Queue.SelectedFilter);
            Assert.Null(statuses.SelectedItem);
            Assert.Equal([1L], shell.Queue.Rows.Select(r => r.Id));
            Assert.Equal(0, shell.Queue.WatcherFilters[0].NewCount);

            statuses.SelectedIndex = 0;
            window.UpdateLayout();
            Assert.Same(shell.Queue.Filters[0], shell.Queue.SelectedFilter);
            Assert.Null(watchers.SelectedItem);
            Assert.Equal(2, shell.Queue.Rows.Count);
        })));

        Assert.Empty(errors);
    }

    [Fact]
    public async Task The_watchers_window_binds_its_view_model()
    {
        await using var shell = new ShellHarness();
        shell.Engine.Watchers =
        [
            Watcher(1, "Kanal A", lastError: TestItems.Error("error.network.timeout", "Timed out."), needsLogin: true),
            Watcher(2, "Liste", kind: WatcherKind.Playlist, enabled: false),
        ];
        await shell.StartAndWaitAsync();
        await shell.Until(() => shell.Store.Watchers.Count == 2);
        var viewModel = new WatchersViewModel(shell.Session, shell.Localization, shell.Format, shell.Prompts, new FakeWatcherEditor(), shell.Queue);

        var errors = BindingErrors.Record(() => MainWindowTests.OnStaThread(() => Shown(shell, new WatchersWindow(viewModel), window =>
        {
            var list = (DataGrid)window.FindName("WatcherList");
            Assert.Equal(2, list.Items.Count);
            Assert.Equal(Visibility.Collapsed, ((TextBlock)window.FindName("EmptyText")).Visibility);
            Assert.False(((Button)window.FindName("EditWatcherButton")).IsEnabled);
            Assert.Contains(Descendants<TextBlock>(list), t => t.Text == "Kanal A");
            Assert.Contains(Descendants<TextBlock>(list), t => t.Text == viewModel.Rows[0].NeedsLoginText);

            list.SelectedIndex = 1;
            Assert.Same(viewModel.Rows[1], viewModel.Selected);
            Assert.True(((Button)window.FindName("CheckNowButton")).IsEnabled);
            var enabled = Descendants<CheckBox>(list).ToList();
            Assert.Equal([true, false], enabled.Select(c => c.IsChecked == true));
        })));

        Assert.Empty(errors);
    }

    [Fact]
    public async Task The_editor_binds_a_new_and_an_existing_watcher()
    {
        await using var shell = new ShellHarness();
        var created = new WatcherEditorViewModel(shell.Session, shell.Localization, shell.Prompts);
        var edited = new WatcherEditorViewModel(shell.Session, shell.Localization, shell.Prompts, Watcher(1, "Kanal A", folder: @"D:\İzle"));

        var errors = BindingErrors.Record(() => MainWindowTests.OnStaThread(() =>
        {
            Shown(shell, new WatcherEditorWindow(created), window =>
            {
                Assert.Equal("İzleyici ekle", window.Title);
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("BackfillPanel")).Visibility);
                Assert.False(((Button)window.FindName("SaveButton")).IsEnabled);
                ((TextBox)window.FindName("UrlBox")).Text = "https://www.youtube.com/@kanal";
                Assert.True(((Button)window.FindName("SaveButton")).IsEnabled);
                ((CheckBox)window.FindName("VideosBox")).IsChecked = false;
                Assert.False(((Button)window.FindName("SaveButton")).IsEnabled);
                ((CheckBox)window.FindName("BackfillBox")).IsChecked = true;
                ((TextBox)window.FindName("BackfillCountBox")).Text = "12";
                Assert.Equal(12, created.BackfillCount);
            });

            Shown(shell, new WatcherEditorWindow(edited), window =>
            {
                Assert.Equal("İzleyiciyi düzenle", window.Title);
                Assert.True(((TextBox)window.FindName("UrlBox")).IsReadOnly);
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("LookUpButton")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("BackfillPanel")).Visibility);
                Assert.Equal("Kanal A", ((TextBlock)window.FindName("ResolvedName")).Text);
                Assert.Equal(@"D:\İzle", ((TextBox)window.FindName("FolderBox")).Text);
            });
        }));

        Assert.Empty(errors);
    }
}
