using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Toolkit.Uwp.Notifications;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>Shows toasts, so the notification logic can be tested without Windows' notification center.</summary>
public interface IToastPresenter
{
    /// <summary>A toast was clicked: its action and argument. May be raised on any thread.</summary>
    event EventHandler<ToastActivation>? Activated;

    void Show(AppToast toast);
}

/// <param name="Action">The clicked toast's action.</param>
/// <param name="Argument">Its argument, if any.</param>
public sealed record ToastActivation(ToastAction Action, string? Argument);

/// <summary>
/// Windows toasts through <c>Microsoft.Toolkit.Uwp.Notifications</c> (PLAN.md §7.3, docs/spikes/velopack.md). The
/// toolkit registers the process's AUMID (Velopack's once installed) and a COM activator, so a click also reaches an
/// app that was not running: Windows starts it with <c>-ToastActivated</c>, and the click arrives here once it subscribes.
/// </summary>
public sealed partial class ToolkitToastPresenter : IToastPresenter, IDisposable
{
    private const string ActionKey = "action";
    private const string ArgumentKey = "arg";

    private readonly ILogger _logger;
    private EventHandler<ToastActivation>? _activated;
    private bool _subscribed;

    public ToolkitToastPresenter(ILogger<ToolkitToastPresenter> logger) => _logger = logger;

    public event EventHandler<ToastActivation>? Activated
    {
        add
        {
            _activated += value;
            Subscribe();
        }

        remove => _activated -= value;
    }

    public void Show(AppToast toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        try
        {
            var builder = new ToastContentBuilder()
                .AddArgument(ActionKey, toast.Action.ToString())
                .AddText(toast.Text);
            if (toast.Argument is not null)
            {
                builder.AddArgument(ArgumentKey, toast.Argument);
            }

            if (toast.Detail is not null)
            {
                builder.AddText(toast.Detail);
            }

            builder.Show();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            // Notifications turned off, or no notification platform: not worth more than a log line.
            LogShowFailed(_logger, ex);
        }
    }

    public void Dispose()
    {
        if (_subscribed)
        {
            ToastNotificationManagerCompat.OnActivated -= OnToolkitActivated;
        }
    }

    /// <summary>Parses a click's arguments; null when they are not one of the app's toasts.</summary>
    public static ToastActivation? Parse(string? arguments)
    {
        if (string.IsNullOrEmpty(arguments))
        {
            return null;
        }

        try
        {
            var args = ToastArguments.Parse(arguments);
            if (!args.TryGetValue(ActionKey, out var action) || !Enum.TryParse<ToastAction>(action, ignoreCase: false, out var parsed)
                || !Enum.IsDefined(parsed) || int.TryParse(action, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                return null;
            }

            return new ToastActivation(parsed, args.TryGetValue(ArgumentKey, out var argument) ? argument : null);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            return null;
        }
    }

    private void Subscribe()
    {
        if (_subscribed)
        {
            return;
        }

        _subscribed = true;
        try
        {
            ToastNotificationManagerCompat.OnActivated += OnToolkitActivated;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            LogShowFailed(_logger, ex);
        }
    }

    private void OnToolkitActivated(ToastNotificationActivatedEventArgsCompat e)
    {
        if (Parse(e.Argument) is { } activation)
        {
            _activated?.Invoke(this, activation);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not show a toast")]
    private static partial void LogShowFailed(ILogger logger, Exception exception);
}
