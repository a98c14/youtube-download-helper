using System.Windows;
using System.Windows.Controls;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.Tests.ViewModels;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.App.Views;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Tools;
using static YoutubeDownloadHelper.App.Tests.Views.AddWindowTests;

namespace YoutubeDownloadHelper.App.Tests.Views;

/// <summary>The first-run wizard renders every page without binding errors.</summary>
[Collection(ViewTests.Collection)]
public sealed class FirstRunWindowTests
{
    [Fact]
    public async Task Every_page_binds_its_view_model()
    {
        await using var shell = new ShellHarness();
        await shell.StartAndWaitAsync();
        var viewModel = new FirstRunViewModel(FirstRunViewModelTests.Services(
            shell, new FakeAutostart(), new FakeBrowserLogin(), new FakeWebView2Runtime { Installed = false }));
        var tools = viewModel.Pages.OfType<ToolsPageViewModel>().Single();
        shell.Engine.Publish(EventTypes.ToolInstall, new ToolInstallData(ToolNames.YtDlp, "2026.11.20", ToolInstallStatus.Downloading, 10, 100, null));
        await shell.Until(() => tools.Tools.Any(t => t.HasPercent));

        var errors = BindingErrors.Record(() => MainWindowTests.OnStaThread(() => Shown(shell, new FirstRunWindow(viewModel), window =>
        {
            var content = (ContentControl)window.FindName("PageContent");
            for (var i = 0; i < viewModel.Pages.Count; i++)
            {
                viewModel.Index = i;
                viewModel.CurrentPage.Enter();
                window.UpdateLayout();
                Assert.Same(viewModel.CurrentPage, content.Content);
                // #105: the page's title and subtitle are in the wizard's header band.
                Assert.Equal(viewModel.CurrentPage.Title, ((TextBlock)window.FindName("PageTitle")).Text);
                var subtitle = ((TextBlock)window.FindName("PageSubtitle")).Text;
                Assert.False(string.IsNullOrWhiteSpace(subtitle));
                Assert.NotEqual(viewModel.CurrentPage.Key + "Subtitle", subtitle);
            }

            var finish = (Button)window.FindName("FinishButton");
            var next = (Button)window.FindName("NextButton");
            Assert.Equal(Visibility.Visible, finish.Visibility);
            Assert.Equal(Visibility.Collapsed, next.Visibility);

            viewModel.Index = viewModel.Pages.ToList().IndexOf(tools);
            window.UpdateLayout();
            Assert.Contains(Descendants<ProgressBar>(content), p => !p.IsIndeterminate && p.Value == 10);
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("SkipButton")).Visibility);
            Assert.Equal(Visibility.Visible, ((Button)window.FindName("CancelButton")).Visibility);
        })));

        Assert.Empty(errors);
    }
}
