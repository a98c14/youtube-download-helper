using System.Windows;

namespace YoutubeDownloadHelper.App.Tests.Views;

/// <summary>
/// The app theme (App.xaml's dictionaries) as application resources, so views resolve their
/// <c>{StaticResource …}</c> theme keys in tests. The app's <c>App</c> class needs the whole host, so a plain
/// <see cref="Application"/> holds them. Theme dictionaries are sealed and frozen when fetched, which lets every test's
/// STA thread use them.
/// <para>
/// Consequence: once this ran, <see cref="Application.Current"/> is set and owned by that (finished) thread. Code that
/// reads <c>Application.Current.Windows</c> or <c>MainWindow</c> on a test thread, such as the real dialog services
/// (<c>UserPrompts</c> and the <c>I*Window</c> implementations), throws a cross-thread
/// <see cref="InvalidOperationException"/> instead of seeing <see langword="null"/>. Tests use fakes for those.
/// </para>
/// </summary>
internal static class AppTheme
{
    /// <summary>App.xaml's merged dictionaries, in order (<c>ThemeTests</c> checks that they match).</summary>
    internal static readonly string[] Dictionaries =
    [
        "/PresentationFramework.Aero;component/themes/aero.normalcolor.xaml",
        "/YoutubeDownloadHelper;component/Resources/Theme/Colors.xaml",
        "/YoutubeDownloadHelper;component/Resources/Theme/Typography.xaml",
        "/YoutubeDownloadHelper;component/Resources/Theme/Icons.xaml",
        "/YoutubeDownloadHelper;component/Resources/Theme/Controls.xaml",
        "/YoutubeDownloadHelper;component/Resources/Theme/Controls.Main.xaml",
        "/YoutubeDownloadHelper;component/Resources/Theme/Controls.Dialogs.xaml",
        "/YoutubeDownloadHelper;component/Resources/AppIcon.xaml",
    ];

    private static readonly Lock Gate = new();

    public static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (Application.Current is not null)
            {
                return;
            }

            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    foreach (var source in Dictionaries)
                    {
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(source, UriKind.Relative) });
                    }
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure is not null)
            {
                throw new InvalidOperationException("Loading the app theme failed.", failure);
            }
        }
    }
}
