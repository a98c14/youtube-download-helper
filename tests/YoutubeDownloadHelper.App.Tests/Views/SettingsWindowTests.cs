using System.Windows.Controls;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.Tests.ViewModels;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.App.Views;
using static YoutubeDownloadHelper.App.Tests.Views.AddWindowTests;

namespace YoutubeDownloadHelper.App.Tests.Views;

/// <summary>The Settings window renders every page without binding errors.</summary>
[Collection(ViewTests.Collection)]
public sealed class SettingsWindowTests
{
    [Fact]
    public async Task Every_page_binds_its_view_model()
    {
        await using var shell = new ShellHarness();
        await shell.StartAndWaitAsync();
        var viewModel = SettingsViewModel.Create(SettingsViewModelTests.Services(
            shell, new FakeAutostart(), new CloseToTraySetting(shell.Preferences, shell.Session)));
        await viewModel.LoadAsync();

        var errors = BindingErrors.Record(() => MainWindowTests.OnStaThread(() => Shown(shell, new SettingsWindow(viewModel), window =>
        {
            var pages = (ListBox)window.FindName("PageList");
            Assert.Equal(viewModel.Pages.Count, pages.Items.Count);
            var content = (ContentControl)window.FindName("PageContent");
            foreach (var page in viewModel.Pages)
            {
                pages.SelectedItem = page;
                window.UpdateLayout();
                Assert.Same(page, viewModel.SelectedPage);
                Assert.Same(page, content.Content);
                Assert.Contains(Descendants<TextBlock>(content), t => t.Text == page.Title);
            }

            pages.SelectedItem = viewModel.Pages.OfType<AdvancedSettingsViewModel>().Single();
            window.UpdateLayout();
            var port = Descendants<TextBox>(content).Single(t => t.Name == "ApiPortBox");
            Assert.Equal("47815", port.Text);
            Assert.True(((Button)window.FindName("ApplyButton")).IsEnabled);
        })));

        Assert.Empty(errors);
    }
}
