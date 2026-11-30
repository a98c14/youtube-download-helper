namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// The app's command line. Only <c>--minimized</c> is for users (the autostart entry, PLAN.md §9); the others are for
/// development (README, "UI development"). Arguments the app does not know, e.g. Velopack's, are ignored.
/// </summary>
public sealed record AppOptions
{
    public const string MinimizedArg = "--minimized";

    public const string DataRootArg = "--data-root";

    public const string EngineArg = "--engine";

    public const string FakeToolsArg = "--fake-tools";

    /// <summary>Windows starts the app with this when a toast is clicked while it is not running (PLAN.md §7.3).</summary>
    public const string ToastActivatedArg = "-ToastActivated";

    /// <summary>Start in the tray, without showing the main window.</summary>
    public bool Minimized { get; init; }

    /// <summary>Started by a click on a toast: the click's action decides what shows, so the app starts in the tray.</summary>
    public bool ToastActivated { get; init; }

    /// <summary>
    /// Another data folder than <c>%LOCALAPPDATA%\YoutubeDownloadHelperData</c>: the app looks for the engine's
    /// discovery file and writes its logs there, and an engine it starts gets <c>--Engine:DataRoot</c>.
    /// </summary>
    public string? DataRoot { get; init; }

    /// <summary>The engine executable to start instead of the one next to the app.</summary>
    public string? EnginePath { get; init; }

    /// <summary>An engine the app starts uses this executable (FakeYtDlp) for yt-dlp, ffmpeg and Deno.</summary>
    public string? FakeToolsPath { get; init; }

    /// <summary>Arguments that were not recognized (logged, otherwise ignored).</summary>
    public IReadOnlyList<string> Ignored { get; init; } = [];

    /// <summary>Reads <c>--name value</c> and <c>--name=value</c>; names are case-insensitive.</summary>
    public static AppOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var options = new AppOptions();
        var ignored = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var separator = arg.IndexOf('=', StringComparison.Ordinal);
            var name = separator < 0 ? arg : arg[..separator];
            string? Value()
            {
                if (separator >= 0)
                {
                    return arg[(separator + 1)..];
                }

                return i + 1 < args.Count ? args[++i] : null;
            }

            if (Is(name, MinimizedArg) && separator < 0)
            {
                options = options with { Minimized = true };
            }
            else if (Is(name, ToastActivatedArg) && separator < 0)
            {
                options = options with { ToastActivated = true };
            }
            else if (Is(name, DataRootArg))
            {
                options = options with { DataRoot = NonEmpty(Value()) };
            }
            else if (Is(name, EngineArg))
            {
                options = options with { EnginePath = NonEmpty(Value()) };
            }
            else if (Is(name, FakeToolsArg))
            {
                options = options with { FakeToolsPath = NonEmpty(Value()) };
            }
            else
            {
                ignored.Add(arg);
            }
        }

        return options with { Ignored = ignored };
    }

    private static bool Is(string name, string expected) => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
