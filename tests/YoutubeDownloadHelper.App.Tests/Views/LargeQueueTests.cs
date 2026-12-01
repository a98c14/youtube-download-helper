using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Contracts.Queue;

namespace YoutubeDownloadHelper.App.Tests.Views;

/// <summary>
/// Runs on its own, after the other tests: it keeps the CPU busy for seconds, which would slow the timing-sensitive
/// tests running beside it, and its own timings mean more without them.
/// </summary>
[CollectionDefinition(LargeQueueTests.Collection, DisableParallelization = true)]
public sealed class LargeQueueCollection
{
}

/// <summary>Issue #52: the main window stays smooth with 1,000+ items.</summary>
[Collection(Collection)]
public sealed class LargeQueueTests
{
    public const string Collection = "LargeQueue";

    /// <summary>
    /// The table realizes only the rows on screen, and refilling it (sorting, filtering, searching) stays far from
    /// what a user would notice. The time budgets are loose so a slow CI machine passes; they catch quadratic work,
    /// which takes many seconds at this size. Losing virtualization fails the row counts (1,500 realized rows).
    /// </summary>
    [Fact]
    public async Task A_queue_of_1500_items_realizes_only_the_visible_rows_and_refills_quickly()
    {
        const int count = 1500;
        var budget = TimeSpan.FromSeconds(3);
        await using var shell = new ShellHarness();
        shell.Engine.Items = [.. Enumerable.Range(1, count).Select(i => TestItems.Item(
            i,
            (i % 4) switch { 0 => ItemState.Paused, 1 => ItemState.Completed, _ => ItemState.Queued },
            i % 4 == 1 ? 0 : i,
            updatedAt: TestItems.Start.AddMinutes(i)))];
        await shell.StartAndWaitAsync();
        await shell.Until(() => shell.Queue.TotalCount == count, "The fake engine's items did not load.");

        MainWindowTests.OnStaThread(() => MainWindowTests.WithWindow(shell, window =>
        {
            window.ShowActivated = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000;
            window.Top = -20000;
            window.Width = 1280;
            window.Height = 800;

            var timings = new List<string>();
            var watch = Stopwatch.StartNew();
            window.Show();
            window.UpdateLayout();
            timings.Add(Timing("show", watch.Elapsed));

            var grid = (DataGrid)window.FindName("QueueGrid");
            Assert.True(grid.Items.Count > 1000, $"Only {grid.Items.Count} rows are in the table.");
            Assert.InRange(RealizedRows(grid), 1, 100);

            var steps = new List<(string Step, Action Act)>
            {
                ("sort by title", () => shell.Queue.SortBy(QueueColumn.Title)),
                ("sort descending", () => shell.Queue.SortBy(QueueColumn.Title)),
                ("search", () => shell.Queue.SearchText = "Video 1"),
                ("clear search", () => shell.Queue.SearchText = string.Empty),
                ("filter", () => shell.Queue.SelectedFilter = shell.Queue.Filters[^1]),
                ("all items", () => shell.Queue.SelectedFilter = shell.Queue.Filters[0]),
                ("queue order", () => shell.Queue.SortBy(QueueColumn.Position)),
            };
            foreach (var (step, act) in steps)
            {
                watch.Restart();
                shell.Read(() =>
                {
                    act();
                    return 0;
                });
                window.UpdateLayout();
                timings.Add(Timing(step, watch.Elapsed));
                Assert.InRange(RealizedRows(grid), 0, 100);
            }

            grid.ScrollIntoView(grid.Items[^1]);
            window.UpdateLayout();
            Assert.InRange(RealizedRows(grid), 1, 100);

            var slow = timings.Where(t => t.EndsWith('!')).ToList();
            Assert.True(slow.Count == 0, $"Over {budget.TotalSeconds:0} s: {string.Join(", ", timings)}");

            string Timing(string step, TimeSpan elapsed) =>
                string.Create(CultureInfo.InvariantCulture, $"{step} {elapsed.TotalMilliseconds:0} ms{(elapsed > budget ? "!" : string.Empty)}");
        }));
    }

    private static int RealizedRows(DataGrid grid) =>
        Enumerable.Range(0, grid.Items.Count).Count(i => grid.ItemContainerGenerator.ContainerFromIndex(i) is not null);
}
