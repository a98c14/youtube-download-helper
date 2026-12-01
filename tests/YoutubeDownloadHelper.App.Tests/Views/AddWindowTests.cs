using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.App.Views;
using YoutubeDownloadHelper.Contracts.Resolve;
using static YoutubeDownloadHelper.App.Tests.Fakes.TestResolves;

namespace YoutubeDownloadHelper.App.Tests.Views;

/// <summary>The Add dialog and the playlist picker render their view models without binding errors.</summary>
[Collection(ViewTests.Collection)]
public sealed class AddWindowTests
{
    [Fact]
    public async Task The_add_window_binds_its_view_model()
    {
        await using var shell = new ShellHarness();
        var viewModel = new AddViewModel(shell.Session, shell.Localization, shell.Format, shell.Prompts, new FakePlaylistPicker());
        viewModel.Results.Add(new AddResultViewModel("Video", "https://www.youtube.com/watch?v=aaaaaaaaaaa", AddResultKind.Added, "Eklendi", null));
        viewModel.Results.Add(new AddResultViewModel("merhaba", "merhaba", AddResultKind.Invalid, "Geçersiz", "Bağlantı değil."));

        var errors = BindingErrors.Record(() => MainWindowTests.OnStaThread(() => Shown(shell, new AddWindow(viewModel), window =>
        {
            var presets = (ComboBox)window.FindName("PresetBox");
            Assert.Equal(5, presets.Items.Count);
            Assert.Same(viewModel.Presets[0], presets.SelectedItem);

            ((CheckBox)window.FindName("PausedBox")).IsChecked = true;
            Assert.True(viewModel.AddPaused);

            ((TextBox)window.FindName("UrlBox")).Text = "https://www.youtube.com/watch?v=bbbbbbbbbbb";
            Assert.True(((Button)window.FindName("AddButton")).IsEnabled);

            var results = (DataGrid)window.FindName("ResultList");
            Assert.Equal(Visibility.Visible, results.Visibility);
            Assert.Equal(2, results.Items.Count);
        })));

        Assert.Empty(errors);
    }

    [Fact]
    public async Task The_picker_lists_thousands_of_videos_virtualized_and_checks_them()
    {
        await using var shell = new ShellHarness();
        await shell.StartAndWaitAsync();
        var entries = Enumerable.Range(0, 5000)
            .Select(i => Video("v" + i.ToString("D10", System.Globalization.CultureInfo.InvariantCulture), duration: 61,
                availability: i == 1 ? "subscriber_only" : null, duplicate: i == 2 ? EntryDuplicate.Downloaded : null))
            .ToList();
        var picker = new PlaylistPickerViewModel(shell.Store.Client!, shell.Localization, shell.Format,
            Playlist("https://www.youtube.com/playlist?list=PL1", "Liste", entries, truncated: true));

        var errors = BindingErrors.Record(() => MainWindowTests.OnStaThread(() => Shown(shell, new PlaylistPickerWindow(picker), window =>
        {
            Assert.Equal("Liste", ((TextBlock)window.FindName("ListTitle")).Text);
            Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("TabsPanel")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("BackButton")).Visibility);

            var list = (DataGrid)window.FindName("VideoList");
            Assert.Equal(5000, list.Items.Count);
            var rows = Descendants<DataGridRow>(list).ToList();
            Assert.InRange(rows.Count, 1, 100);

            Assert.Equal(4999, picker.SelectedCount);
            var first = Descendants<CheckBox>(rows[0]).Single();
            first.IsChecked = false;
            Assert.Equal(4998, picker.SelectedCount);
            Assert.Equal(picker.SelectedText, ((TextBlock)window.FindName("SelectedLabel")).Text);
            Assert.True(((Button)window.FindName("ConfirmButton")).IsEnabled);
        })));

        Assert.Empty(errors);
    }

    [Fact]
    public async Task The_picker_lists_a_channels_tabs()
    {
        await using var shell = new ShellHarness();
        await shell.StartAndWaitAsync();
        var picker = new PlaylistPickerViewModel(shell.Store.Client!, shell.Localization, shell.Format,
            Playlist("https://www.youtube.com/@kanal", "Kanal", [
                Tab("https://www.youtube.com/@kanal/videos", "Videolar"),
                Tab("https://www.youtube.com/@kanal/shorts", "Shorts"),
            ]));

        var errors = BindingErrors.Record(() => MainWindowTests.OnStaThread(() => Shown(shell, new PlaylistPickerWindow(picker), window =>
        {
            Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("TabsPanel")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("VideoPanel")).Visibility);
            var tabs = (DataGrid)window.FindName("TabList");
            Assert.Equal(2, tabs.Items.Count);
            // The tabs' Open links (the table's own select-all corner button is hidden).
            var open = Descendants<Button>(tabs).Where(b => b.Visibility == Visibility.Visible).ToList();
            Assert.Equal(2, open.Count);
            Assert.All(open, b => Assert.True(b.IsEnabled));
        })));

        Assert.Empty(errors);
    }

    internal static void Shown<T>(ShellHarness shell, T window, Action<T> test)
        where T : Window
    {
        LocExtension.Source = shell.Localization;
        window.ShowActivated = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000;
        window.Top = -20000;
        try
        {
            window.Show();
            window.UpdateLayout();
            test(window);
        }
        finally
        {
            window.Close();
        }
    }

    internal static IEnumerable<TChild> Descendants<TChild>(DependencyObject parent)
        where TChild : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TChild match)
            {
                yield return match;
            }

            foreach (var nested in Descendants<TChild>(child))
            {
                yield return nested;
            }
        }
    }

    /// <summary>Collects WPF's data binding errors (the "System.Windows.Data Error" trace).</summary>
    internal sealed class BindingErrors : TraceListener
    {
        private readonly List<string> _errors = [];

        public static IReadOnlyList<string> Record(Action action)
        {
            // WPF traces bindings only under a debugger, unless the sources are refreshed.
            PresentationTraceSources.Refresh();
            var listener = new BindingErrors();
            var source = PresentationTraceSources.DataBindingSource;
            var level = source.Switch.Level;
            source.Switch.Level = SourceLevels.Error;
            source.Listeners.Add(listener);
            try
            {
                action();
            }
            finally
            {
                source.Listeners.Remove(listener);
                source.Switch.Level = level;
            }

            lock (listener._errors)
            {
                return [.. listener._errors];
            }
        }

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            lock (_errors)
            {
                _errors.Add(message ?? string.Empty);
            }
        }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args)
        {
            if (eventType <= TraceEventType.Error)
            {
                WriteLine(args is null || format is null ? format : string.Format(System.Globalization.CultureInfo.InvariantCulture, format, args));
            }
        }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
        {
            if (eventType <= TraceEventType.Error)
            {
                WriteLine(message);
            }
        }
    }
}
