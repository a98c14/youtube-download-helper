using System.Runtime.ExceptionServices;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.Views;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.Tests.Views;

/// <summary>Acceptance (#51): switching the language at runtime updates open windows, with no restart.</summary>
[Collection(ViewTests.Collection)]
public sealed class LiveLanguageSwitchTests
{
    [Fact]
    public async Task Switching_language_updates_an_open_main_window()
    {
        await using var shell = new ShellHarness();
        OnStaThread(() =>
        {
            LocExtension.Source = shell.Localization;
            var window = new MainWindow(shell.ViewModel, shell.Preferences);
            try
            {
                var retry = (Button)window.FindName("RetryButton");
                var placeholder = (TextBlock)window.FindName("EmptyText");
                var status = (TextBlock)window.FindName("ConnectionStatus");
                Assert.Equal("Yeniden dene", retry.Content);
                Assert.Equal("Kuyruk boş. İndirme eklemek için Ekle'ye tıklayın.", placeholder.Text);
                Assert.Equal("Motor başlatılıyor…", status.Text);

                shell.Localization.SetLanguage(UiLanguages.English);

                // Loc bindings (resources) and view-model texts alike.
                Assert.Equal("Try again", retry.Content);
                Assert.Equal("The queue is empty. Click Add to download something.", placeholder.Text);
                Assert.Equal("Starting the engine…", status.Text);
            }
            finally
            {
                window.AllowClose = true;
                window.Close();
            }
        });
    }

    [Fact]
    public void Loc_in_any_XAML_follows_the_language()
    {
        OnStaThread(() =>
        {
            var localization = new LocalizationService();
            LocExtension.Source = localization;
            var text = (TextBlock)XamlReader.Parse(
                """
                <TextBlock xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                           xmlns:v="clr-namespace:YoutubeDownloadHelper.App.Views;assembly=YoutubeDownloadHelper"
                           Text="{v:Loc Error_OpenLogs}" />
                """);

            Assert.Equal("Günlükleri aç", text.Text);
            localization.SetLanguage(UiLanguages.English);
            Assert.Equal("Open logs", text.Text);
            localization.SetLanguage(UiLanguages.Turkish);
            Assert.Equal("Günlükleri aç", text.Text);
        });
    }

    private static void OnStaThread(Action test)
    {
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
