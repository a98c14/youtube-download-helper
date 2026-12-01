using System.IO;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.Tests.Services;

public sealed class StartupTests
{
    [Fact]
    public void Command_line_is_parsed_and_unknown_arguments_are_ignored()
    {
        var options = AppOptions.Parse(["--MINIMIZED", "--data-root", @"C:\dev\İndirgeç", "--engine=C:\\e\\engine.exe", "--veloapp-firstrun", "--fake-tools", ""]);

        Assert.True(options.Minimized);
        Assert.Equal(@"C:\dev\İndirgeç", options.DataRoot);
        Assert.Equal(@"C:\e\engine.exe", options.EnginePath);
        Assert.Null(options.FakeToolsPath);
        Assert.Equal(["--veloapp-firstrun"], options.Ignored);
        Assert.False(AppOptions.Parse([]).Minimized);
        Assert.False(options.ToastActivated);
        Assert.True(AppOptions.Parse(["-ToastActivated"]).ToastActivated);
    }

    [Fact]
    public void The_installed_app_starts_the_engine_next_to_it_with_no_arguments()
    {
        var paths = new AppPaths(installDir: @"C:\Users\u\AppData\Local\YoutubeDownloadHelper\current");
        var launch = EngineLaunchOptions.From(new AppOptions(), paths);

        Assert.Equal(@"C:\Users\u\AppData\Local\YoutubeDownloadHelper\current\YoutubeDownloadHelper.Engine.exe", launch.EnginePath);
        Assert.Empty(launch.Arguments());
        Assert.True(paths.IsDefaultDataRoot);
        Assert.EndsWith(@"YoutubeDownloadHelperData\engine.json", paths.EngineJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Dev_mode_passes_the_data_folder_and_the_fake_tools_to_the_engine()
    {
        var options = AppOptions.Parse(["--data-root", @"C:\dev\data", "--engine", @"C:\dev\engine.exe", "--fake-tools", @"C:\dev\fake.exe"]);
        var paths = new AppPaths(options.DataRoot);
        var launch = EngineLaunchOptions.From(options, paths);

        Assert.False(paths.IsDefaultDataRoot);
        Assert.Equal(@"C:\dev\data\logs", paths.LogsDir);
        Assert.Equal(@"C:\dev\engine.exe", launch.EnginePath);
        Assert.Equal(
            [
                @"--Engine:DataRoot=C:\dev\data",
                @"--Engine:Tools:YtDlp=C:\dev\fake.exe",
                @"--Engine:Tools:Ffmpeg=C:\dev\fake.exe",
                @"--Engine:Tools:Deno=C:\dev\fake.exe",
            ],
            launch.Arguments());
    }

    [Fact]
    public void Launching_a_missing_engine_throws_EngineLaunchException()
    {
        var launcher = new ProcessEngineLauncher(new EngineLaunchOptions(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.exe")));
        Assert.Throws<EngineLaunchException>(() => launcher.Launch());
    }

    [Fact]
    public void A_second_instance_asks_the_first_to_show_itself()
    {
        var name = SingleInstance.NameFor(Path.Combine(Path.GetTempPath(), $"İndirgeç {Guid.NewGuid():N}"));
        using var first = SingleInstance.TryAcquire(name);
        Assert.NotNull(first);
        using var activated = new ManualResetEventSlim();
        first.Activated += (_, _) => activated.Set();

        Assert.Null(SingleInstance.TryAcquire(name));
        Assert.True(SingleInstance.ActivateExisting(name));

        Assert.True(activated.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Instances_are_per_data_folder_and_released_on_dispose()
    {
        var root = Path.Combine(Path.GetTempPath(), $"İndirgeç {Guid.NewGuid():N}");
        Assert.Equal(SingleInstance.NameFor(root), SingleInstance.NameFor(root.ToUpperInvariant() + Path.DirectorySeparatorChar));
        Assert.NotEqual(SingleInstance.NameFor(root), SingleInstance.NameFor(root + "-other"));
        Assert.False(SingleInstance.ActivateExisting(SingleInstance.NameFor(root)));

        var first = SingleInstance.TryAcquire(SingleInstance.NameFor(root));
        Assert.NotNull(first);
        first.Dispose();
        using var again = SingleInstance.TryAcquire(SingleInstance.NameFor(root));
        Assert.NotNull(again);
    }

    [Fact]
    public void Preferences_round_trip_and_a_damaged_file_gives_the_defaults()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"İndirgeç ılık {Guid.NewGuid():N}");
        try
        {
            var store = new AppPreferencesStore(Path.Combine(folder, "app.json"));
            Assert.Equal(new AppPreferences(), store.Load());

            Assert.True(store.Save(new AppPreferences(UiLanguages.English)));
            Assert.Equal(UiLanguages.English, store.Load().UiLanguage);

            File.WriteAllText(store.Path, "{ not json");
            Assert.Equal(new AppPreferences(), store.Load());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
