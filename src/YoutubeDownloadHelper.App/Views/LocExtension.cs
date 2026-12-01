using System.Windows.Data;
using System.Windows.Markup;
using YoutubeDownloadHelper.App.Services;

namespace YoutubeDownloadHelper.App.Views;

/// <summary>
/// Localized text in XAML: <c>Text="{v:Loc Error_Retry}"</c>. It binds to <see cref="LocalizationService"/>'s indexer,
/// so a language switch updates every open window (PLAN.md §7.5). The key is a resource name in
/// <c>Resources\Strings.resx</c>; in code, use <c>nameof(Strings.Key)</c> so it is checked by the compiler.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension()
    {
    }

    public LocExtension(string key) => Key = key;

    /// <summary>The service every <c>Loc</c> binds to; the app sets it at start-up, before any window is created.</summary>
    public static LocalizationService Source { get; set; } = new();

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = Source, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
