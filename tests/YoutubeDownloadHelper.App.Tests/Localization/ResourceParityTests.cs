using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Text.RegularExpressions;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.Tests.Localization;

/// <summary>
/// PLAN.md §7.5: every key exists in both languages with the same placeholders, and every message code the engine
/// can send has a translation.
/// </summary>
public sealed partial class ResourceParityTests
{
    private static readonly IReadOnlyDictionary<string, string> Turkish = Load(UiLanguages.Turkish);
    private static readonly IReadOnlyDictionary<string, string> English = Load("en");

    [Fact]
    public void Turkish_is_the_neutral_language() =>
        Assert.Equal(
            UiLanguages.Turkish,
            typeof(Strings).Assembly.GetCustomAttribute<NeutralResourcesLanguageAttribute>()?.CultureName);

    [Fact]
    public void Both_languages_have_the_same_keys()
    {
        Assert.NotEmpty(Turkish);
        Assert.Empty(Turkish.Keys.Except(English.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal));
        Assert.Empty(English.Keys.Except(Turkish.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Both_languages_have_the_same_placeholders()
    {
        var mismatches = Turkish
            .Where(t => English.TryGetValue(t.Key, out var en) && !Placeholders(t.Value).SetEquals(Placeholders(en)))
            .Select(t => $"{t.Key}: [{string.Join(", ", Placeholders(t.Value))}] vs [{string.Join(", ", Placeholders(English[t.Key]))}]")
            .ToList();
        Assert.Empty(mismatches);
    }

    [Fact]
    public void No_text_is_empty() =>
        Assert.Empty(Turkish.Concat(English).Where(e => string.IsNullOrWhiteSpace(e.Value)).Select(e => e.Key));

    [Fact]
    public void Ui_texts_use_numbered_placeholders_that_format()
    {
        // UI texts (Area_Name) are string.Format templates; engine codes (a.b.c) use their args' names.
        foreach (var (key, value) in Turkish.Concat(English).Where(e => !e.Key.Contains('.', StringComparison.Ordinal)))
        {
            var numbers = Placeholders(value).Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToList();
            var args = new object[numbers.Count == 0 ? 0 : numbers.Max() + 1];
            Array.Fill(args, "x");
            _ = string.Format(CultureInfo.InvariantCulture, value, args);
            Assert.True(numbers.Count == 0 || numbers.Max() < numbers.Distinct().Count(), $"{key} skips a placeholder number.");
        }
    }

    [Fact]
    public void Engine_codes_use_named_placeholders()
    {
        foreach (var (key, value) in Turkish.Concat(English).Where(e => e.Key.Contains('.', StringComparison.Ordinal)))
        {
            Assert.All(Placeholders(value), p => Assert.Matches("^[a-z][A-Za-z]*$", p));
            Assert.True(PlaceholderPattern().Matches(value).Count == value.Count(c => c == '{'), $"{key} has an unbalanced brace.");
        }
    }

    [Fact]
    public void Every_engine_message_code_in_Contracts_has_a_translation()
    {
        var codes = typeof(AppIdentity).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: true, IsSealed: true, Name: var name } && name.EndsWith("Codes", StringComparison.Ordinal))
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.Contains("error.auth.membersOnly", codes);
        Assert.Contains("notify.item.completed", codes);
        Assert.Empty(codes.Where(c => !Turkish.ContainsKey(c)).Order(StringComparer.Ordinal));
    }

    private static HashSet<string> Placeholders(string text) =>
        [.. PlaceholderPattern().Matches(text).Select(m => m.Groups["name"].Value)];

    private static IReadOnlyDictionary<string, string> Load(string culture)
    {
        // tryParents: false, so a key missing in English is not filled from Turkish.
        var set = Strings.ResourceManager.GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No {culture} resources.");
        return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!, StringComparer.Ordinal);
    }

    [GeneratedRegex(@"\{(?<name>[A-Za-z0-9]+)(?:[,:][^}]*)?\}")]
    private static partial Regex PlaceholderPattern();
}
