using Microsoft.Win32;
using YoutubeDownloadHelper.App.Services;

namespace YoutubeDownloadHelper.App.Tests.Services;

/// <summary>"Start with Windows" writes the Run entry (PLAN.md §9); the tests use their own key under HKCU.</summary>
public sealed class RegistryAutostartTests : IDisposable
{
    private readonly string _keyPath = @"Software\YoutubeDownloadHelper.Tests-" + Guid.NewGuid().ToString("N");
    private readonly RegistryAutostart _autostart;

    public RegistryAutostartTests() =>
        _autostart = new RegistryAutostart(new AppPaths(@"C:\Veri", @"C:\Kullanıcılar\ılık\AppData\Local\YoutubeDownloadHelper\current"), _keyPath);

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);


    [Fact]
    public void The_real_entry_is_in_the_users_run_key()
    {
        Assert.Equal(@"Software\Microsoft\Windows\CurrentVersion\Run", RegistryAutostart.RunKeyPath);
        Assert.Equal("YoutubeDownloadHelper", RegistryAutostart.ValueName);
    }

    [Fact]
    public void It_is_off_without_the_key()
    {
        Assert.False(_autostart.IsEnabled);
        Assert.True(_autostart.Set(false));
        Assert.False(_autostart.IsEnabled);
    }

    [Fact]
    public void On_writes_the_app_minimized_from_the_install_folder_and_off_removes_it()
    {
        Assert.True(_autostart.Set(true));

        Assert.True(_autostart.IsEnabled);
        Assert.Equal(
            "\"C:\\Kullanıcılar\\ılık\\AppData\\Local\\YoutubeDownloadHelper\\current\\YoutubeDownloadHelper.exe\" --minimized",
            Read());

        Assert.True(_autostart.Set(false));
        Assert.False(_autostart.IsEnabled);
        Assert.Null(Read());
    }

    [Fact]
    public void Off_keeps_other_entries_and_on_replaces_an_old_one()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_keyPath))
        {
            key.SetValue("Other", "other.exe");
            key.SetValue(RegistryAutostart.ValueName, @"""D:\eski\YoutubeDownloadHelper.exe"" --minimized");
        }

        Assert.True(_autostart.IsEnabled);
        Assert.True(_autostart.Set(true));
        Assert.Equal(_autostart.Command, Read());

        Assert.True(_autostart.Set(false));
        using var after = Registry.CurrentUser.OpenSubKey(_keyPath);
        Assert.Equal("other.exe", after?.GetValue("Other"));
    }

    private string? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath);
        return key?.GetValue(RegistryAutostart.ValueName) as string;
    }
}
