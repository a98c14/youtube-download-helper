using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>The Add button's stand-in until #53: one URL per line, playlists expanded.</summary>
public sealed class PlaceholderAddViewModelTests : IAsyncDisposable
{
    private readonly ShellHarness _shell = new();

    public ValueTask DisposeAsync() => _shell.DisposeAsync();

    [Fact]
    public async Task It_adds_each_line_and_keeps_what_was_not_added_with_the_reason()
    {
        await _shell.StartAndWaitAsync();
        var vm = new PlaceholderAddViewModel(_shell.Session, _shell.Localization);
        var completed = 0;
        vm.Completed += (_, _) => completed++;
        Assert.False(vm.AddCommand.CanExecute(null));

        vm.Urls = " https://fake.test/a \r\n\r\nhttps://fake.test/bad\n";
        Assert.True(vm.AddCommand.CanExecute(null));
        await vm.AddCommand.ExecuteAsync(null);

        Assert.Equal(
            """POST /api/v1/items {"urls":["https://fake.test/a","https://fake.test/bad"],"paused":false,"force":false,"expandPlaylists":"all"}""",
            Assert.Single(_shell.Engine.Bodies));
        Assert.Equal(0, completed);
        Assert.Equal("https://fake.test/bad", vm.Urls);
        Assert.StartsWith("1 eklendi, 1 eklenmedi. ", vm.Message, StringComparison.Ordinal);

        vm.Urls = "https://fake.test/b";
        await vm.AddCommand.ExecuteAsync(null);
        Assert.Equal(1, completed);
        Assert.Null(vm.Message);
    }
}
