using System.Text.Json;
using Atoll.Core.Settings;
using Xunit;

namespace Atoll.Core.Tests;

public class EditorSettingsTests
{
    [Fact]
    public void Defaults_AutoSaveOff_FourSpaces()
    {
        var s = new AppSettings().Editor;
        Assert.Equal(AutoSaveMode.Off, s.AutoSave);
        Assert.Equal(4, s.TabSize);
        Assert.True(s.InsertSpaces);
        Assert.Equal("Cascadia Code,Consolas,Courier New", s.FontFamilyList);
    }

    [Fact]
    public void Normalize_RepairsHandEditedValues()
    {
        var s = new EditorSettings
        {
            FontFamily = "  ",
            FontSize = 300,
            TabSize = 0,
            Ruler = -5,
            AutoSaveDelaySeconds = 0,
            AutoSave = (AutoSaveMode)42,
        };
        s.Normalize();
        Assert.Equal(EditorSettings.DefaultFontFamily, s.FontFamily);
        Assert.Equal(EditorSettings.MaxFontSize, s.FontSize);
        Assert.Equal(1, s.TabSize);
        Assert.Equal(0, s.Ruler);
        Assert.Equal(1, s.AutoSaveDelaySeconds);
        Assert.Equal(AutoSaveMode.Off, s.AutoSave);
    }

    [Fact]
    public void Zoom_StaysWithinLimits()
    {
        var s = new EditorSettings { FontSize = 13 };
        Assert.Equal(14, s.Zoomed(1));
        Assert.Equal(EditorSettings.MinFontSize, s.Zoomed(-100));
        Assert.Equal(EditorSettings.MaxFontSize, s.Zoomed(100));
    }

    [Fact]
    public void FontList_DoesNotRepeatAFallback()
    {
        var s = new EditorSettings { FontFamily = "consolas" };
        Assert.Equal("consolas,Courier New", s.FontFamilyList);
    }

    [Fact]
    public void OlderSettingsFile_WithoutEditorSection_GetsDefaults()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""{ "LastFolder": "D:\\IDE" }""")!;
        Assert.NotNull(settings.Editor);
        Assert.Equal(EditorSettings.DefaultFontSize, settings.Editor.FontSize);
    }
}
