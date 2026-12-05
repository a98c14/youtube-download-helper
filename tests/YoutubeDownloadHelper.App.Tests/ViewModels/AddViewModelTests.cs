using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Contracts.Resolve;
using static YoutubeDownloadHelper.App.Tests.Fakes.TestResolves;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>The Add dialog: clipboard prefill, options, resolving, the picker, and the per-URL results.</summary>
public sealed class AddViewModelTests : IAsyncDisposable
{
    private const string VideoUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
    private const string PlaylistUrl = "https://www.youtube.com/playlist?list=PL1";

    private readonly ShellHarness _shell = new();
    private readonly FakePlaylistPicker _picker = new();

    public ValueTask DisposeAsync() => _shell.DisposeAsync();

    [Fact]
    public async Task It_prefills_youtube_urls_from_the_clipboard_and_the_preset_and_folder_from_the_settings()
    {
        await _shell.StartAndWaitAsync();
        _shell.Engine.Settings = _shell.Engine.Settings with { DefaultPresetId = "720p", DownloadFolder = @"D:\İndirilenler" };
        _shell.Prompts.Clipboard = "https://vimeo.com/1\r\n" + VideoUrl;
        var vm = NewViewModel();

        await vm.LoadAsync();

        Assert.Equal(VideoUrl, vm.Urls);
        Assert.Equal("720p", vm.SelectedPreset?.Id);
        Assert.Equal(@"Varsayılan: D:\İndirilenler\<kanal>", vm.DefaultFolderText);
        Assert.Equal(["En iyi kalite", "1080p", "720p", "Yalnızca ses (M4A)", "Yalnızca ses (MP3)"], vm.Presets.Select(p => p.Name));
    }

    [Theory]
    [InlineData("https://vimeo.com/1", "")]
    [InlineData("not a link", "")]
    [InlineData(null, "")]
    public async Task Other_clipboard_text_leaves_the_box_empty(string? clipboard, string expected)
    {
        await _shell.StartAndWaitAsync();
        _shell.Prompts.Clipboard = clipboard;
        var vm = NewViewModel();

        await vm.LoadAsync();

        Assert.Equal(expected, vm.Urls);
        Assert.Equal("best", vm.SelectedPreset?.Id);
    }

    [Fact]
    public async Task What_the_user_typed_is_not_replaced_by_the_clipboard()
    {
        await _shell.StartAndWaitAsync();
        _shell.Prompts.Clipboard = VideoUrl;
        var vm = NewViewModel();
        vm.Urls = "https://youtu.be/typed";

        await vm.LoadAsync();

        Assert.Equal("https://youtu.be/typed", vm.Urls);
    }

    [Fact]
    public async Task Video_urls_are_added_without_resolving_with_the_chosen_options()
    {
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();
        var completed = 0;
        vm.Completed += (_, _) => completed++;
        Assert.False(vm.AddCommand.CanExecute(null));

        vm.Urls = $" {VideoUrl} \r\n\r\nhttps://youtu.be/abcdefghijk\n";
        vm.SelectedPreset = vm.Presets.Single(p => p.Id == "audio-mp3");
        vm.Folder = "D:/Videos";
        vm.AddPaused = true;
        await vm.AddCommand.ExecuteAsync(null);

        Assert.Equal(
            $$"""POST /api/v1/items {"urls":["{{VideoUrl}}","https://youtu.be/abcdefghijk"],"presetId":"audio-mp3","folder":"D:/Videos","paused":true,"force":false,"expandPlaylists":"none","transcript":false}""",
            Assert.Single(_shell.Engine.Bodies));
        Assert.Empty(_shell.Engine.Resolved);
        Assert.Equal(1, completed);
        Assert.All(vm.Results, r => Assert.Equal("Eklendi", r.Outcome));
        Assert.Null(vm.Message);
    }

    [Fact]
    public async Task Save_a_transcript_starts_from_the_setting_and_is_sent_with_the_items()
    {
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();
        await vm.LoadAsync();
        Assert.False(vm.SaveTranscript);

        _shell.Engine.Settings = _shell.Engine.Settings with { SaveTranscript = true };
        vm = NewViewModel();
        await vm.LoadAsync();
        Assert.True(vm.SaveTranscript);

        vm.Urls = VideoUrl;
        await vm.AddCommand.ExecuteAsync(null);
        Assert.EndsWith("\"transcript\":true}",Assert.Single(_shell.Engine.Bodies), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Other_urls_are_resolved_and_a_video_is_added_with_its_title()
    {
        await _shell.StartAndWaitAsync();
        _shell.Engine.Resolutions["https://vimeo.com/1"] = SingleVideo("https://vimeo.com/1", "Vimeo videosu");
        var vm = NewViewModel();
        vm.Urls = "https://vimeo.com/1";

        await vm.AddCommand.ExecuteAsync(null);

        Assert.Equal(["https://vimeo.com/1"], _shell.Engine.Resolved);
        Assert.Contains("\"urls\":[\"https://vimeo.com/1\"]", Assert.Single(_shell.Engine.Bodies), StringComparison.Ordinal);
        Assert.Equal("Vimeo videosu", Assert.Single(vm.Results).Title);
        Assert.Empty(_picker.Shown);
    }

    [Fact]
    public async Task A_playlist_opens_the_picker_and_its_selection_is_added_as_video_ids_with_results_per_video()
    {
        await _shell.StartAndWaitAsync();
        _shell.Engine.Resolutions[PlaylistUrl] = Playlist(PlaylistUrl, "Liste", [
            Video("aaaaaaaaaaa", "Birinci"),
            Video("bbbbbbbbbbb", "İkinci", duplicate: EntryDuplicate.Downloaded),
            Video("dupdupdupdu", "Üçüncü"),
            Video("x", "Dördüncü", url: "https://other.test/x"),
        ]);
        var vm = NewViewModel();
        var completed = 0;
        vm.Completed += (_, _) => completed++;
        vm.Urls = "bad-input\n" + PlaylistUrl;

        await vm.AddCommand.ExecuteAsync(null);

        var picker = Assert.Single(_picker.Shown);
        Assert.Equal("Liste", picker.Title);
        Assert.Equal(
            """POST /api/v1/items {"urls":["bad-input","https://other.test/x"],"videoIds":["aaaaaaaaaaa","dupdupdupdu"],"presetId":"best","paused":false,"force":false,"expandPlaylists":"none","transcript":false}""",
            Assert.Single(_shell.Engine.Bodies));
        Assert.Equal(
            [
                ("bad-input", "Geçersiz", "Geçerli bir adres değil: bad-input"),
                ("Dördüncü", "Eklendi", null),
                ("Birinci", "Eklendi", null),
                ("Üçüncü", "Zaten var", "Zaten kuyrukta: dupdupdupdu"),
            ],
            vm.Results.Select(r => (r.Title, r.Outcome, r.Reason)));
        Assert.Equal("2 eklendi, 1 zaten var, 1 eklenemedi.", vm.Message);
        Assert.Equal("bad-input", vm.Urls);
        Assert.Equal(0, completed);
    }

    [Fact]
    public async Task A_failed_lookup_and_a_cancelled_picker_stay_in_the_box_while_the_rest_is_added()
    {
        await _shell.StartAndWaitAsync();
        _shell.Engine.Resolutions[PlaylistUrl] = Playlist(PlaylistUrl, "Liste", [Video("aaaaaaaaaaa")]);
        _picker.OnPick = _ => false;
        var vm = NewViewModel();
        vm.Urls = string.Join("\n", "https://www.youtube.com/@yok", PlaylistUrl, VideoUrl);

        await vm.AddCommand.ExecuteAsync(null);

        Assert.Equal(["https://www.youtube.com/@yok", PlaylistUrl], _shell.Engine.Resolved);
        Assert.Contains($"\"urls\":[\"{VideoUrl}\"]", Assert.Single(_shell.Engine.Bodies), StringComparison.Ordinal);
        Assert.Equal(
            [
                (VideoUrl, "Eklendi", null),
                ("https://www.youtube.com/@yok", "Başarısız", "Video bulunamadı (HTTP 404)."),
                ("Liste", "Atlandı", "Video seçimi iptal edildi."),
            ],
            vm.Results.Select(r => (r.Title, r.Outcome, r.Reason)));
        Assert.Equal("1 eklendi, 0 zaten var, 2 eklenemedi.", vm.Message);
        Assert.Equal("https://www.youtube.com/@yok" + Environment.NewLine + PlaylistUrl, vm.Urls);
    }

    [Fact]
    public async Task Nothing_is_sent_when_every_url_failed()
    {
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();
        vm.Urls = "https://www.youtube.com/@yok";

        await vm.AddCommand.ExecuteAsync(null);

        Assert.Empty(_shell.Engine.Bodies);
        Assert.Equal("Başarısız", Assert.Single(vm.Results).Outcome);
    }

    [Fact]
    public async Task Without_an_engine_it_says_so()
    {
        var vm = NewViewModel();
        vm.Urls = VideoUrl;

        await vm.AddCommand.ExecuteAsync(null);

        Assert.Equal("Motora ulaşılamadı. Biraz sonra yeniden deneyin.", vm.Message);
        Assert.Equal(VideoUrl, vm.Urls);
    }

    [Fact]
    public void The_folder_can_be_chosen_and_reset_to_the_default()
    {
        var vm = NewViewModel();
        Assert.False(vm.UseDefaultFolderCommand.CanExecute(null));

        _shell.Prompts.FolderAnswer = @"D:\Videolar";
        vm.BrowseFolderCommand.Execute(null);
        Assert.Equal(@"D:\Videolar", vm.Folder);
        Assert.True(vm.HasCustomFolder);

        _shell.Prompts.FolderAnswer = null;
        vm.BrowseFolderCommand.Execute(null);
        Assert.Equal(@"D:\Videolar", vm.Folder);
        Assert.Equal(["folder: ", @"folder: D:\Videolar"], _shell.Prompts.Asked);

        vm.UseDefaultFolderCommand.Execute(null);
        Assert.Equal(string.Empty, vm.Folder);
        Assert.False(vm.HasCustomFolder);
    }

    private AddViewModel NewViewModel() => new(_shell.Session, _shell.Localization, _shell.Format, _shell.Prompts, _picker);
}
