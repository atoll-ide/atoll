using System;
using System.IO;
using Atoll.Core.Settings;
using Xunit;

namespace Atoll.Core.Tests;

public sealed class DataFolderTests : IDisposable
{
    private readonly string _appData = Path.Combine(Path.GetTempPath(), "atoll-data-" + Guid.NewGuid().ToString("N"));

    public DataFolderTests() => Directory.CreateDirectory(_appData);

    public void Dispose() => Directory.Delete(_appData, recursive: true);

    [Fact]
    public void Fresh_install_uses_the_Atoll_folder()
    {
        Assert.Equal(Path.Combine(_appData, "Atoll"), SettingsStore.ResolveFolder(_appData, null));
        Assert.False(Directory.Exists(Path.Combine(_appData, "Atoll"))); // created when something is saved
    }

    [Fact]
    public void Folder_of_an_older_version_is_renamed_with_its_contents()
    {
        var legacy = Path.Combine(_appData, SettingsStore.LegacyFolderName);
        Directory.CreateDirectory(Path.Combine(legacy, "plugins", "sftp"));
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "{}");

        var folder = SettingsStore.ResolveFolder(_appData, null);

        Assert.Equal(Path.Combine(_appData, "Atoll"), folder);
        Assert.False(Directory.Exists(legacy));
        Assert.True(File.Exists(Path.Combine(folder, "settings.json")));
        Assert.True(Directory.Exists(Path.Combine(folder, "plugins", "sftp")));
    }

    [Fact]
    public void Existing_Atoll_folder_wins_and_the_old_one_is_left_alone()
    {
        Directory.CreateDirectory(Path.Combine(_appData, "Atoll"));
        var legacy = Directory.CreateDirectory(Path.Combine(_appData, SettingsStore.LegacyFolderName)).FullName;

        Assert.Equal(Path.Combine(_appData, "Atoll"), SettingsStore.ResolveFolder(_appData, null));
        Assert.True(Directory.Exists(legacy));
    }

    [Fact]
    public void Locked_old_folder_is_used_as_it_is()
    {
        var legacy = Directory.CreateDirectory(Path.Combine(_appData, SettingsStore.LegacyFolderName)).FullName;
        using var held = File.Open(Path.Combine(legacy, "errors.log"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(legacy, SettingsStore.ResolveFolder(_appData, null));
        Assert.False(Directory.Exists(Path.Combine(_appData, "Atoll")));
    }

    [Fact]
    public void Custom_profile_folder_is_taken_as_given()
    {
        Directory.CreateDirectory(Path.Combine(_appData, SettingsStore.LegacyFolderName));
        var custom = Path.Combine(_appData, "profile");

        Assert.Equal(custom, SettingsStore.ResolveFolder(_appData, custom));
        Assert.True(Directory.Exists(Path.Combine(_appData, SettingsStore.LegacyFolderName)));
    }
}
