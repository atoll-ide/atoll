using System.Linq;
using Atoll.Core.Settings;
using Xunit;

namespace Atoll.Core.Tests;

public class RecentFoldersTests
{
    [Fact]
    public void NewestFirst_NoDuplicatesWhateverTheCaseOrSlash()
    {
        var settings = new AppSettings();
        settings.RememberFolder(@"D:\IDE");
        settings.RememberFolder(@"C:\site");
        settings.RememberFolder(@"d:\ide\");
        Assert.Equal(new[] { @"d:\ide", @"C:\site" }, settings.RecentFolders);
    }

    [Fact]
    public void KeepsAtMostTen()
    {
        var settings = new AppSettings();
        for (var i = 0; i < 15; i++)
        {
            settings.RememberFolder($@"C:\p{i}");
        }

        Assert.Equal(AppSettings.MaxRecentFolders, settings.RecentFolders.Count);
        Assert.Equal(@"C:\p14", settings.RecentFolders.First());
        Assert.Equal(@"C:\p5", settings.RecentFolders.Last());
    }

    [Fact]
    public void DriveRoot_StaysARoot()
    {
        var settings = new AppSettings();
        settings.RememberFolder(@"E:\");
        Assert.Equal(@"E:\", settings.RecentFolders.Single());
    }
}
