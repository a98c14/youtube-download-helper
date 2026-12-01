using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.Contracts.Events;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>What clicking a toast does.</summary>
public enum ToastAction
{
    /// <summary>Shows the main window.</summary>
    OpenWindow,

    /// <summary>Explorer on the downloaded file (<see cref="AppToast.Argument"/>), with the file selected.</summary>
    OpenFolder,

    /// <summary>Raises <see cref="AppEvents.LoginRequested"/>.</summary>
    Login,

    /// <summary>Raises <see cref="AppEvents.UpdateRequested"/>.</summary>
    Update,
}

/// <summary>A toast notification (PLAN.md §7.3), already in the UI language. The header is the app's name.</summary>
/// <param name="Text">The first line.</param>
/// <param name="Detail">A second line, if any.</param>
/// <param name="Action">What a click does.</param>
/// <param name="Argument">The action's argument (the file for <see cref="ToastAction.OpenFolder"/>).</param>
public sealed record AppToast(string Text, string? Detail, ToastAction Action, string? Argument = null);

/// <summary>Turns the engine's <c>notify</c> events into toasts (PLAN.md §6.3, §7.3).</summary>
public static class ToastMapper
{
    /// <summary>The toast for a <c>notify</c> event, in the UI language; null for a code the app does not know.</summary>
    public static AppToast? Map(NotifyData notify, LocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(notify);
        ArgumentNullException.ThrowIfNull(localization);
        var message = notify.Message;
        var text = localization.Localize(message);
        switch (message.Code)
        {
            case NotifyCodes.ItemCompleted:
                return message.Args.TryGetValue("filePath", out var file) && !string.IsNullOrWhiteSpace(file)
                    ? new AppToast(text, localization[nameof(Strings.Toast_OpenFolderHint)], ToastAction.OpenFolder, file)
                    : new AppToast(text, null, ToastAction.OpenWindow);

            case NotifyCodes.ItemFailed:
                return new AppToast(text, FailureDetail(message.Args, localization), ToastAction.OpenWindow);

            case NotifyCodes.AuthLoginNeeded:
                return new AppToast(text, localization[nameof(Strings.Toast_LoginHint)], ToastAction.Login);

            case NotifyCodes.WatcherNewItems:
                return new AppToast(text, null, ToastAction.OpenWindow);

            default:
                return null;
        }
    }

    /// <summary>The toast that announces an app update (#62 shows it).</summary>
    public static AppToast UpdateAvailable(string version, LocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        return new AppToast(
            localization.Format(nameof(Strings.Toast_UpdateAvailable), version),
            localization[nameof(Strings.Toast_UpdateHint)],
            ToastAction.Update);
    }

    /// <summary>Why the download failed: its error code's text, when that needs no args.</summary>
    private static string? FailureDetail(IReadOnlyDictionary<string, string> args, LocalizationService localization) =>
        args.TryGetValue("errorCode", out var code)
        && !string.IsNullOrEmpty(code)
        && localization.TryGet(code) is { } template
        && LocalizationService.TryFill(template, null, out var detail)
            ? detail
            : null;
}
