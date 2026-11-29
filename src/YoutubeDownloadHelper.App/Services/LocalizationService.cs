using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Text;
using System.Windows.Data;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// The UI language (PLAN.md §7.5): Turkish by default, or English. Text comes from <c>Resources\Strings.resx</c>
/// (Turkish) and <c>Strings.en.resx</c>. XAML binds through the <c>Loc</c> markup extension to <see cref="this[string]"/>,
/// and a language switch raises its change notification, so open windows update at once.
/// <para>
/// Engine messages (<see cref="EngineMessage"/>) are localized by their code: a resource with the code as its name, whose
/// <c>{name}</c> placeholders are filled from the message's args. When there is none, or an arg it needs is missing, the
/// engine's English <see cref="EngineMessage.Message"/> is shown.
/// </para>
/// <para>
/// The culture is only used to show things; the threads' cultures stay as they are (the Turkish-I rule).
/// </para>
/// </summary>
public sealed class LocalizationService : INotifyPropertyChanged
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo(UiLanguages.Turkish);

    private readonly ResourceManager _resources;

    public LocalizationService(ResourceManager? resources = null) => _resources = resources ?? Strings.ResourceManager;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The language changed (after the bindings were told).</summary>
    public event EventHandler? LanguageChanged;

    /// <summary>The UI culture: <c>tr-TR</c> or <c>en-US</c>.</summary>
    public CultureInfo Culture { get; private set; } = Turkish;

    /// <summary>The language code (<see cref="UiLanguages"/>).</summary>
    public string Language => Culture.Name;

    /// <summary>The text of a resource; <c>[key]</c> when there is none.</summary>
    public string this[string key] => TryGet(key) ?? $"[{key}]";

    /// <summary>Whether <paramref name="language"/> is one of <see cref="UiLanguages.All"/>.</summary>
    public static bool IsSupported(string? language) =>
        language is not null && UiLanguages.All.Contains(language, StringComparer.OrdinalIgnoreCase);

    /// <summary>Switches the language; false (and nothing changes) when it is not supported.</summary>
    public bool SetLanguage(string? language)
    {
        if (!IsSupported(language))
        {
            return false;
        }

        var culture = CultureInfo.GetCultureInfo(UiLanguages.All.First(l => string.Equals(l, language, StringComparison.OrdinalIgnoreCase)));
        if (culture.Equals(Culture))
        {
            return true;
        }

        Culture = culture;
        OnPropertyChanged(nameof(Culture));
        OnPropertyChanged(nameof(Language));
        OnPropertyChanged(Binding.IndexerName);
        LanguageChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>The text of a resource, or null when there is none.</summary>
    public string? TryGet(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _resources.GetString(key, Culture);
    }

    /// <summary>A resource with <c>{0}</c>-style placeholders, formatted with the UI culture.</summary>
    public string Format(string key, params object?[] args) => string.Format(Culture, this[key], args);

    /// <summary>An engine message in the UI language, or its English text when it has no translation.</summary>
    public string Localize(EngineMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return TryGet(message.Code) is { } template && TryFill(template, message.Args, out var text) ? text : message.Message;
    }

    /// <summary>Replaces each <c>{name}</c> with its arg; false when one is missing or a brace is unbalanced.</summary>
    public static bool TryFill(string template, IReadOnlyDictionary<string, string>? args, out string text)
    {
        var result = new StringBuilder(template.Length);
        var i = 0;
        while (i < template.Length)
        {
            var open = template.IndexOf('{', i);
            if (open < 0)
            {
                result.Append(template, i, template.Length - i);
                break;
            }

            var close = template.IndexOf('}', open + 1);
            if (close < 0 || args is null || !args.TryGetValue(template[(open + 1)..close], out var value))
            {
                text = template;
                return false;
            }

            result.Append(template, i, open - i).Append(value);
            i = close + 1;
        }

        text = result.ToString();
        return true;
    }

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
