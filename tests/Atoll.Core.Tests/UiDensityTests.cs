using Atoll.Core.Settings;
using Xunit;

namespace Atoll.Core.Tests;

public sealed class UiDensityTests
{
    [Fact]
    public void NormalIsTheLookTheIdeAlwaysHad()
    {
        var m = UiDensity.For(UiDensity.Normal);
        Assert.Equal(13, m.FontSize);
        Assert.Equal(11, m.SmallFontSize);
        Assert.Equal(24, m.RowHeight);
        Assert.Equal(28, m.PaletteRowHeight);
        Assert.Equal(0, m.PaddingDelta);
        Assert.Equal(5, UiDensity.Pad(5, m));
    }

    [Fact]
    public void EverySizeGrowsFromCompactToSpacious()
    {
        var compact = UiDensity.For(UiDensity.Compact);
        var normal = UiDensity.For(UiDensity.Normal);
        var spacious = UiDensity.For(UiDensity.Spacious);
        foreach (var (a, b) in new[] { (compact, normal), (normal, spacious) })
        {
            Assert.True(a.FontSize < b.FontSize);
            Assert.True(a.SmallFontSize < b.SmallFontSize);
            Assert.True(a.MediumFontSize < b.MediumFontSize);
            Assert.True(a.LargeFontSize < b.LargeFontSize);
            Assert.True(a.RowHeight < b.RowHeight);
            Assert.True(a.SearchRowHeight < b.SearchRowHeight);
            Assert.True(a.PaletteRowHeight < b.PaletteRowHeight);
            Assert.True(a.WindowButtonHeight < b.WindowButtonHeight);
            Assert.True(a.PaddingDelta < b.PaddingDelta);
        }
    }

    [Fact]
    public void UnknownValuesAndTinyPaddingsAreKeptSane()
    {
        Assert.Equal(UiDensity.For(UiDensity.Spacious), UiDensity.For(7));
        Assert.Equal(UiDensity.For(UiDensity.Compact), UiDensity.For(-3));
        Assert.Equal(1, UiDensity.Pad(2, UiDensity.For(UiDensity.Compact))); // never 0 or below
    }
}
