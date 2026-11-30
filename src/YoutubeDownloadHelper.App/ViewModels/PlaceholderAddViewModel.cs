using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts.Queue;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// The Add button's stand-in until the Add dialog (#53): URLs, one per line, added with the default preset and folder;
/// playlists and channels are expanded to all their videos. What could not be added stays in the box with the reason.
/// </summary>
public sealed partial class PlaceholderAddViewModel(EngineSession session, LocalizationService localization) : ObservableObject
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _urls = string.Empty;

    [ObservableProperty]
    private string? _message;

    /// <summary>Everything was added: the dialog closes.</summary>
    public event EventHandler? Completed;

    private bool CanAdd() => Lines().Count > 0;

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddAsync()
    {
        Message = null;
        if (session.Store.Client is not { } client)
        {
            Message = localization[nameof(Strings.Notice_EngineUnreachable)];
            return;
        }

        try
        {
            var response = await client.AddItemsAsync(new AddItemsRequest(Urls: Lines(), ExpandPlaylists: PlaylistExpansion.All));
            var rejected = response.Results.Where(r => r.Outcome != AddItemOutcome.Added).ToList();
            if (rejected.Count == 0)
            {
                Completed?.Invoke(this, EventArgs.Empty);
                return;
            }

            var reason = rejected.Select(r => r.Message).FirstOrDefault(m => m is not null);
            Message = localization.Format(
                nameof(Strings.AddPlaceholder_Result),
                response.Results.Count - rejected.Count,
                rejected.Count,
                reason is null ? string.Empty : localization.Localize(reason));
            Urls = string.Join(Environment.NewLine, rejected.Select(r => r.Input).Distinct(StringComparer.Ordinal));
        }
        catch (EngineApiException ex)
        {
            Message = localization.Localize(ex.Error);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            Message = localization[nameof(Strings.Notice_EngineUnreachable)];
        }
    }

    private List<string> Lines() =>
        [.. Urls.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
