using Atoll.Core.Settings;

namespace Atoll.Core.Tests;

public class PaneModeSettingsTests
{
    [Fact]
    public void Remembers_forgets_and_ignores_case()
    {
        var settings = new AppSettings();
        settings.SetPaneMode(@"C:\Docs\README.md", "Split");

        Assert.Equal("Split", settings.GetPaneMode(@"c:\docs\readme.md"));

        settings.SetPaneMode(@"c:\docs\readme.md", "Pane");
        Assert.Equal("Pane", Assert.Single(settings.PaneModes).Mode);

        settings.SetPaneMode(@"C:\Docs\README.md", null);
        Assert.Empty(settings.PaneModes);
        Assert.Null(settings.GetPaneMode(@"C:\Docs\README.md"));
    }

    [Fact]
    public void Keeps_the_most_recent_files()
    {
        var settings = new AppSettings();
        for (var i = 0; i < AppSettings.MaxPaneModes + 5; i++)
        {
            settings.SetPaneMode($@"C:\f{i}.md", "Split");
        }

        settings.SetPaneMode(@"C:\f5.md", "Pane"); // used again: moves to the end

        Assert.Equal(AppSettings.MaxPaneModes, settings.PaneModes.Count);
        Assert.Null(settings.GetPaneMode(@"C:\f0.md"));
        Assert.Equal("Pane", settings.PaneModes[^1].Mode);
        Assert.Equal("Split", settings.GetPaneMode($@"C:\f{AppSettings.MaxPaneModes + 4}.md"));
    }
}
