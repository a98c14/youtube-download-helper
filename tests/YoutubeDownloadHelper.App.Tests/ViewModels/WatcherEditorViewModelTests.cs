using System.Net;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Contracts.Watchers;
using static YoutubeDownloadHelper.App.Tests.Fakes.TestResolves;
using static YoutubeDownloadHelper.App.Tests.Fakes.TestWatchers;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>The watcher's Add/Edit dialog: look up, the channel parts, options, create and change.</summary>
public sealed class WatcherEditorViewModelTests : IAsyncDisposable
{
    private const string ChannelUrl = "https://www.youtube.com/@kanal/videos";
    private const string PlaylistUrl = "https://www.youtube.com/playlist?list=PL1";

    private readonly ShellHarness _shell = new();

    public ValueTask DisposeAsync() => _shell.DisposeAsync();

    [Fact]
    public async Task Look_up_shows_the_channel_name_and_a_playlist_has_no_parts()
    {
        _shell.Engine.Resolutions[ChannelUrl] = Playlist(ChannelUrl, "Kanal Adı - Videos", []) with { Id = "UC1", Channel = "Kanal Adı" };
        _shell.Engine.Resolutions[PlaylistUrl] = Playlist(PlaylistUrl, "Liste", []);
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();
        Assert.False(vm.LookUpCommand.CanExecute(null));
        Assert.False(vm.SaveCommand.CanExecute(null));

        vm.Url = " " + ChannelUrl + " ";
        await vm.LookUpCommand.ExecuteAsync(null);
        Assert.Equal("Kanal Adı", vm.ResolvedName);
        Assert.True(vm.IsChannel);
        Assert.True(vm.SaveCommand.CanExecute(null));

        vm.Url = PlaylistUrl;
        Assert.Null(vm.ResolvedName);
        await vm.LookUpCommand.ExecuteAsync(null);
        Assert.Equal("Liste", vm.ResolvedName);
        Assert.True(vm.IsPlaylist);

        // A playlist needs no part; a channel needs one.
        vm.Videos = false;
        Assert.False(vm.NeedsAPart);
        vm.Url = ChannelUrl;
        Assert.True(vm.NeedsAPart);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.Equal([ChannelUrl, PlaylistUrl], _shell.Engine.Resolved);
    }

    [Fact]
    public async Task Look_up_refuses_a_video_and_shows_a_failure()
    {
        _shell.Engine.Resolutions["https://youtu.be/v1"] = SingleVideo("https://youtu.be/v1", "Video");
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();

        vm.Url = "https://youtu.be/v1";
        await vm.LookUpCommand.ExecuteAsync(null);
        Assert.Equal("Bu bir video. İzleyici bir kanalı ya da oynatma listesini takip eder: https://youtu.be/v1", vm.Message);
        Assert.Null(vm.ResolvedName);

        vm.Url = "https://www.youtube.com/@yok";
        await vm.LookUpCommand.ExecuteAsync(null);
        Assert.NotNull(vm.Message);
        Assert.Null(vm.ResolvedName);
    }

    [Fact]
    public async Task Save_creates_the_watcher_with_the_chosen_options()
    {
        await _shell.StartAndWaitAsync();
        _shell.Engine.Settings = _shell.Engine.Settings with { DefaultPresetId = "720p", DownloadFolder = @"D:\İndirilenler" };
        var vm = NewViewModel();
        await vm.LoadAsync();
        Assert.Equal("720p", vm.SelectedPreset?.Id);
        Assert.Equal(@"Varsayılan: D:\İndirilenler\<kanal>", vm.DefaultFolderText);
        Assert.Equal("İzleyici ekle", vm.Title);
        WatcherInfo? saved = null;
        vm.Completed += (_, w) => saved = w;

        vm.Url = ChannelUrl;
        vm.Shorts = true;
        vm.MembersOnly = true;
        vm.SelectedPreset = vm.Presets.Single(p => p.Id == "audio-mp3");
        _shell.Prompts.FolderAnswer = @"E:\Kanal";
        vm.BrowseFolderCommand.Execute(null);
        vm.Backfill = true;
        vm.BackfillCount = 99;
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            $$"""POST /api/v1/watchers {"url":"{{ChannelUrl}}","include":{"videos":true,"shorts":true,"pastStreams":false,"membersOnly":true},"presetId":"audio-mp3","folderOverride":"E:\\Kanal","backfill":"lastN","backfillCount":30,"transcript":false}""",
            Assert.Single(_shell.Engine.Bodies));
        Assert.Null(vm.Message);
        Assert.NotNull(saved);
    }

    [Fact]
    public async Task Save_a_transcript_starts_from_the_setting_for_a_new_watcher_and_is_sent_when_changed()
    {
        _shell.Engine.Settings = _shell.Engine.Settings with { SaveTranscript = true };
        var watcher = Watcher(1, "Kanal A") with { Transcript = false };
        _shell.Engine.Watchers = [watcher];
        await _shell.StartAndWaitAsync();

        var created = NewViewModel();
        await created.LoadAsync();
        Assert.True(created.SaveTranscript);

        // An existing watcher keeps its own flag, whatever the setting.
        var edited = new WatcherEditorViewModel(_shell.Session, _shell.Localization, _shell.Prompts, watcher);
        await edited.LoadAsync();
        Assert.False(edited.SaveTranscript);

        edited.SaveTranscript = true;
        await edited.SaveCommand.ExecuteAsync(null);
        Assert.Equal("""PATCH /api/v1/watchers/1 {"transcript":true}""", Assert.Single(_shell.Engine.Bodies));
    }

    [Fact]
    public async Task A_refused_create_shows_why_and_stays_open()
    {
        await _shell.StartAndWaitAsync();
        var vm = NewViewModel();
        var completed = 0;
        vm.Completed += (_, _) => completed++;
        _shell.Engine.CommandError = (HttpStatusCode.Conflict, WatcherCodes.AlreadyWatched);

        vm.Url = ChannelUrl;
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Bu kanal ya da oynatma listesi zaten izleniyor.", vm.Message);
        Assert.Equal(0, completed);
    }

    [Fact]
    public async Task Edit_shows_the_watcher_and_sends_only_what_changed()
    {
        var watcher = Watcher(1, "Kanal A", include: new WatcherIncludes(Videos: true, Shorts: true), folder: @"D:\İzle");
        _shell.Engine.Watchers = [watcher];
        await _shell.StartAndWaitAsync();
        var vm = new WatcherEditorViewModel(_shell.Session, _shell.Localization, _shell.Prompts, watcher);
        Assert.False(vm.IsNew);
        Assert.True(vm.IsUrlReadOnly);
        Assert.False(vm.LookUpCommand.CanExecute(null));
        Assert.Equal("İzleyiciyi düzenle", vm.Title);
        Assert.Equal("Kanal A", vm.ResolvedName);
        Assert.True(vm.Shorts);
        Assert.Equal(@"D:\İzle", vm.Folder);
        var completed = 0;
        vm.Completed += (_, _) => completed++;

        // Nothing changed: nothing is sent.
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Empty(_shell.Engine.Bodies);
        Assert.Equal(1, completed);

        vm.Shorts = false;
        vm.PastStreams = true;
        vm.UseDefaultFolderCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(
            """PATCH /api/v1/watchers/1 {"include":{"videos":true,"shorts":false,"pastStreams":true,"membersOnly":false},"folderOverride":""}""",
            Assert.Single(_shell.Engine.Bodies));
        Assert.Equal(2, completed);
    }

    [Fact]
    public async Task A_playlist_watcher_has_no_parts_to_change()
    {
        var watcher = Watcher(1, "Liste", kind: WatcherKind.Playlist, include: new WatcherIncludes(Videos: false));
        _shell.Engine.Watchers = [watcher];
        await _shell.StartAndWaitAsync();
        var vm = new WatcherEditorViewModel(_shell.Session, _shell.Localization, _shell.Prompts, watcher);

        Assert.True(vm.IsPlaylist);
        Assert.True(vm.SaveCommand.CanExecute(null));
        vm.SelectedPreset = vm.Presets.Single(p => p.Id == "720p");
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            """PATCH /api/v1/watchers/1 {"presetId":"720p"}""",
            Assert.Single(_shell.Engine.Bodies));
    }

    private WatcherEditorViewModel NewViewModel() => new(_shell.Session, _shell.Localization, _shell.Prompts);
}
