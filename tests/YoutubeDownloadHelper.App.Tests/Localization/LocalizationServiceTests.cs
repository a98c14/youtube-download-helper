using System.ComponentModel;
using System.Windows.Data;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Contracts.Errors;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.Tests.Localization;

public sealed class LocalizationServiceTests
{
    private readonly LocalizationService _localization = new();

    [Fact]
    public void Turkish_is_the_default_whatever_the_Windows_language()
    {
        Assert.Equal(UiLanguages.Turkish, _localization.Language);
        Assert.Equal("Yeniden dene", _localization[nameof(Strings.Error_Retry)]);
    }

    [Fact]
    public void Switching_language_changes_the_text_and_tells_the_bindings()
    {
        var changed = new List<string?>();
        var languageChanged = 0;
        _localization.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        _localization.LanguageChanged += (_, _) => languageChanged++;

        Assert.True(_localization.SetLanguage(UiLanguages.English));

        Assert.Equal("Try again", _localization[nameof(Strings.Error_Retry)]);
        Assert.Contains(Binding.IndexerName, changed);
        Assert.Contains(nameof(LocalizationService.Language), changed);
        Assert.Equal(1, languageChanged);
    }

    [Fact]
    public void Switching_to_the_current_or_an_unknown_language_changes_nothing()
    {
        var changes = 0;
        ((INotifyPropertyChanged)_localization).PropertyChanged += (_, _) => changes++;

        Assert.True(_localization.SetLanguage("TR-tr"));
        Assert.False(_localization.SetLanguage("de-DE"));
        Assert.False(_localization.SetLanguage(null));

        Assert.Equal(0, changes);
        Assert.Equal(UiLanguages.Turkish, _localization.Language);
    }

    [Fact]
    public void A_missing_key_shows_the_key() => Assert.Equal("[Nope_Missing]", _localization["Nope_Missing"]);

    [Fact]
    public void Format_uses_the_ui_culture()
    {
        _localization.SetLanguage(UiLanguages.English);
        Assert.Equal("Restarting the engine (attempt 2 of 3)…", _localization.Format(nameof(Strings.Banner_Restarting), 2, 3));
    }

    [Fact]
    public void An_engine_message_is_localized_from_its_code_and_args()
    {
        var message = new EngineMessage(
            ErrorCodes.ServerError,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["status"] = "503" },
            "YouTube's server answered with an error (HTTP 503).");

        Assert.Equal("YouTube sunucusu bir hata döndürdü (HTTP 503).", _localization.Localize(message));
        _localization.SetLanguage(UiLanguages.English);
        Assert.Equal("YouTube's server answered with an error (HTTP 503).", _localization.Localize(message));
    }

    [Fact]
    public void An_unknown_code_falls_back_to_the_English_message()
    {
        var message = new EngineMessage("notify.watcher.newItems", "Channel A has 3 new videos.");
        Assert.Equal("Channel A has 3 new videos.", _localization.Localize(message));
    }

    [Fact]
    public void A_message_without_an_arg_its_translation_needs_falls_back_to_the_English_message()
    {
        var message = new EngineMessage(NotifyCodes.ItemCompleted, "Downloaded: something");
        Assert.Equal("Downloaded: something", _localization.Localize(message));
    }

    [Fact]
    public void Args_are_inserted_as_they_are()
    {
        var message = new EngineMessage(
            NotifyCodes.ItemCompleted,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["title"] = "{İlginç} başlık", ["itemId"] = "4" },
            "Downloaded: {İlginç} başlık");

        Assert.Equal("İndirildi: {İlginç} başlık", _localization.Localize(message));
    }

    [Theory]
    [InlineData("no braces", true, "no braces")]
    [InlineData("{a} and {b}", true, "1 and 2")]
    [InlineData("{a} and {c}", false, "{a} and {c}")]
    [InlineData("open {a", false, "open {a")]
    public void TryFill(string template, bool filled, string expected)
    {
        var args = new Dictionary<string, string>(StringComparer.Ordinal) { ["a"] = "1", ["b"] = "2" };
        Assert.Equal(filled, LocalizationService.TryFill(template, args, out var text));
        Assert.Equal(expected, text);
    }
}
