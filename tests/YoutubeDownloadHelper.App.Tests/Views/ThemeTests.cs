using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.Tests.ViewModels;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.App.Views;
using static YoutubeDownloadHelper.App.Tests.Fakes.TestResolves;

namespace YoutubeDownloadHelper.App.Tests.Views;

/// <summary>
/// The app theme (#102, PLAN.md §7 "Visual style"): no Fluent leftovers, every window resolves its theme keys, and views
/// use theme keys only (no literal colours or font sizes, no private copies of the shared text styles).
/// </summary>
[Collection(ViewTests.Collection)]
public sealed partial class ThemeTests
{
    private static readonly string AppSource = Path.Combine(FindRepoRoot(), "src", "YoutubeDownloadHelper.App");

    /// <summary>Brush-typed properties a view could set to a literal colour.</summary>
    private const string BrushProperties = "Foreground|Background|BorderBrush|Fill|Stroke|OpacityMask|CaretBrush|SelectionBrush|Color";

    [Fact]
    public void Nothing_in_the_app_references_the_fluent_theme()
    {
        var offenders = Directory.EnumerateFiles(AppSource, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Where(f => !IsBuildOutput(f))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
            .Where(l => FluentReference().IsMatch(l.Text))
            .Select(l => $"{Path.GetRelativePath(AppSource, l.File)}:{l.Line}: {l.Text.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0, "Fluent theme references:\n" + string.Join('\n', offenders));
    }

    [Fact]
    public void The_test_theme_merges_the_same_dictionaries_as_the_app()
    {
        var appXaml = File.ReadAllText(Path.Combine(AppSource, "App.xaml"));
        var sources = MergedDictionarySource().Matches(appXaml).Select(m => m.Groups[1].Value);

        Assert.Equal(AppTheme.Dictionaries, sources);
    }

    [Fact]
    public void Views_use_theme_keys_only()
    {
        var themeKeys = Directory.EnumerateFiles(Path.Combine(AppSource, "Resources", "Theme"), "*.xaml")
            .SelectMany(f => ResourceKeyDefinition().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        var namedColors = typeof(Colors).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Select(p => p.Name)
            .Where(n => !string.Equals(n, nameof(Colors.Transparent), StringComparison.Ordinal))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var offenders = new List<string>();
        foreach (var file in ViewFiles())
        {
            var name = Path.GetFileName(file);
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                foreach (Match key in ResourceKeyDefinition().Matches(line))
                {
                    if (themeKeys.Contains(key.Groups[1].Value))
                    {
                        offenders.Add($"{name}:{i + 1}: redefines the theme key '{key.Groups[1].Value}'");
                    }
                }

                if (LiteralFontSize().IsMatch(line))
                {
                    offenders.Add($"{name}:{i + 1}: literal font size");
                }

                if (HexColor().IsMatch(line) || ColorElement().IsMatch(line))
                {
                    offenders.Add($"{name}:{i + 1}: literal colour");
                }

                foreach (Match value in BrushValue().Matches(line))
                {
                    if (namedColors.Contains(value.Groups["value"].Value))
                    {
                        offenders.Add($"{name}:{i + 1}: literal colour '{value.Groups["value"].Value}'");
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0, "Views must use the theme's keys:\n" + string.Join('\n', offenders));
    }

    [Fact]
    public void View_code_uses_theme_keys_only()
    {
        // #105: the code-behind and the tray icon too: no literal colours, brushes or fonts (theme keys through
        // TryFindResource / SetResourceReference instead).
        var offenders = Directory.EnumerateFiles(Path.Combine(AppSource, "Views"), "*.cs")
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
            .Where(l => LiteralInCode().IsMatch(l.Text))
            .Select(l => $"{Path.GetFileName(l.File)}:{l.Line}: {l.Text.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0, "View code must use the theme's keys:\n" + string.Join('\n', offenders));
    }

    [Theory]
    [InlineData("AddWindow")]
    [InlineData("PlaylistPickerWindow")]
    [InlineData("SettingsWindow")]
    [InlineData("WatchersWindow")]
    [InlineData("WatcherEditorWindow")]
    [InlineData("FirstRunWindow")]
    [InlineData("LoginWindow")]
    public void Every_dialog_uses_the_common_frame(string view)
    {
        // #104: the white content area and the footer band with its buttons, from Controls.Dialogs.xaml (#105: also the
        // first-run wizard and the login window).
        var xaml = File.ReadAllText(Path.Combine(AppSource, "Views", view + ".xaml"));

        foreach (var key in new[] { "DialogContent", "DialogFooter", "DialogButtons" })
        {
            Assert.Contains("{StaticResource " + key + "}", xaml, StringComparison.Ordinal);
        }

        Assert.Matches(@"Style=""\{StaticResource Dialog(Primary)?Button\}""", xaml);
        Assert.DoesNotMatch(@"<Button(?![^>]*Style=)[^>]*IsDefault=""True""", xaml);
    }

    [Fact]
    public async Task Every_window_uses_the_app_window_style_and_resolves_its_resources()
    {
        await using var shell = new ShellHarness();
        await shell.StartAndWaitAsync();
        var settings = SettingsViewModel.Create(SettingsViewModelTests.Services(
            shell, new FakeAutostart(), new CloseToTraySetting(shell.Preferences, shell.Session)));
        var firstRun = new FirstRunViewModel(FirstRunViewModelTests.Services(
            shell, new FakeAutostart(), new FakeBrowserLogin(), new FakeWebView2Runtime { Installed = false }));
        var picker = new PlaylistPickerViewModel(shell.Store.Client!, shell.Localization, shell.Format,
            Playlist("https://www.youtube.com/playlist?list=PL1", "Liste", [Video("aaaaaaaaaaa", duration: 61)], truncated: false));
        var profileFolder = Path.Combine(Path.GetTempPath(), "ydh-theme-" + Guid.NewGuid().ToString("N"));
        using var profile = new WebViewProfile(profileFolder);

        var windows = new List<Func<Window>>
        {
            () => new MainWindow(shell.ViewModel, shell.Preferences),
            () => new AddWindow(new AddViewModel(shell.Session, shell.Localization, shell.Format, shell.Prompts, new FakePlaylistPicker())),
            () => new PlaylistPickerWindow(picker),
            () => new SettingsWindow(settings),
            () => new WatchersWindow(new WatchersViewModel(shell.Session, shell.Localization, shell.Format, shell.Prompts, new FakeWatcherEditor(), shell.Queue)),
            () => new WatcherEditorWindow(new WatcherEditorViewModel(shell.Session, shell.Localization, shell.Prompts)),
            () => new FirstRunWindow(firstRun),
            () => new LoginWindow(profile, shell.Localization),
        };

        var problems = new List<string>();
        var checkedWindows = new List<string>();
        try
        {
            MainWindowTests.OnStaThread(() =>
            {
                LocExtension.Source = shell.Localization;
                foreach (var create in windows)
                {
                    // Constructing the window resolves its window-level StaticResources (a missing one throws);
                    // the keys used in templates and DynamicResources are looked up from the window below.
                    var window = create();
                    var name = window.GetType().Name;
                    checkedWindows.Add(name);
                    if (!ReferenceEquals(window.Style, window.TryFindResource("AppWindow")))
                    {
                        problems.Add($"{name}: does not set Style=\"{{StaticResource AppWindow}}\"");
                    }

                    var xaml = File.ReadAllText(Path.Combine(AppSource, "Views", name + ".xaml"));
                    foreach (var key in ResourceReference().Matches(xaml).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal))
                    {
                        if (window.TryFindResource(key) is null)
                        {
                            problems.Add($"{name}: resource '{key}' not found");
                        }
                    }

                    // The theme's own styles and templates (e.g. Controls.Main.xaml's queue table) refer to keys through
                    // DynamicResource, which fails silently; every key they use resolves from a window too.
                    if (string.Equals(name, nameof(MainWindow), StringComparison.Ordinal))
                    {
                        foreach (var file in Directory.EnumerateFiles(Path.Combine(AppSource, "Resources", "Theme"), "*.xaml"))
                        {
                            foreach (var key in ResourceReference().Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal))
                            {
                                if (window.TryFindResource(key) is null)
                                {
                                    problems.Add($"{Path.GetFileName(file)}: resource '{key}' not found");
                                }
                            }
                        }
                    }

                    window.Close();
                }
            });
        }
        finally
        {
            if (Directory.Exists(profileFolder))
            {
                Directory.Delete(profileFolder, recursive: true);
            }
        }

        Assert.Equal(
            ["MainWindow", "AddWindow", "PlaylistPickerWindow", "SettingsWindow", "WatchersWindow", "WatcherEditorWindow", "FirstRunWindow", "LoginWindow"],
            checkedWindows);
        Assert.Equal(
            ViewFiles().Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal),
            checkedWindows.Order(StringComparer.Ordinal));
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    private static IEnumerable<string> ViewFiles() =>
        Directory.EnumerateFiles(Path.Combine(AppSource, "Views"), "*.xaml");

    private static bool IsBuildOutput(string path)
    {
        var relative = Path.GetRelativePath(AppSource, path);
        return relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "global.json")) && Directory.Exists(Path.Combine(dir.FullName, "src")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (global.json) was not found above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"ThemeMode|Segoe Fluent Icons|Segoe MDL2|\b(SystemFillColor|TextFillColor|AccentTextFillColor|AccentFillColor|DividerStrokeColor|CardBackgroundFillColor|CardStrokeColor|ControlFillColor|ControlStrokeColor|ControlStrongFillColor|ControlStrongStrokeColor|SubtleFillColor|LayerFillColor|LayerOnMicaBaseAltFillColor|SolidBackgroundFillColor|SmokeFillColor|ControlAltFillColor|ControlSolidFillColor|SystemAccentColor)\w*|\bDefault(?!(Editing)?ElementStyle\b)\w+Style\b", RegexOptions.CultureInvariant)]
    private static partial Regex FluentReference();

    [GeneratedRegex(@"<ResourceDictionary\s+Source=""([^""]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex MergedDictionarySource();

    [GeneratedRegex(@"x:Key=""([^""{]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex ResourceKeyDefinition();

    [GeneratedRegex(@"\{(?:StaticResource|DynamicResource)\s+(?:ResourceKey=)?([A-Za-z_][\w.]*)\s*\}", RegexOptions.CultureInvariant)]
    private static partial Regex ResourceReference();

    [GeneratedRegex(@"\bFontSize=""\d|Property=""FontSize""\s+Value=""\d", RegexOptions.CultureInvariant)]
    private static partial Regex LiteralFontSize();

    [GeneratedRegex(@"\b(Colors|Brushes|SystemColors)\.(?!\w*(Key|ResourceKey)\b)\w+|Color\.From|new\s+(SolidColorBrush|LinearGradientBrush|System\.Drawing\.Font|Font)\b|FontSize\s*=\s*\d|""#[0-9A-Fa-f]{3,8}""", RegexOptions.CultureInvariant)]
    private static partial Regex LiteralInCode();

    [GeneratedRegex(@"""#[0-9A-Fa-f]{3,8}""", RegexOptions.CultureInvariant)]
    private static partial Regex HexColor();

    [GeneratedRegex(@"<(SolidColorBrush|LinearGradientBrush|RadialGradientBrush|Color)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ColorElement();

    [GeneratedRegex(@"\b(?:" + BrushProperties + @")=""(?<value>[A-Za-z]+)""|Property=""(?:" + BrushProperties + @")""\s+Value=""(?<value>[A-Za-z]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex BrushValue();
}
