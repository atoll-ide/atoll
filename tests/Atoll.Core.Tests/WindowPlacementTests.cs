using System.Text.Json;
using Atoll.Core.Settings;
using Xunit;

namespace Atoll.Core.Tests;

public class WindowPlacementTests
{
    private static readonly WindowPlacement.Screen Main = new(0, 0, 1920, 1040, 1.25);
    private static readonly WindowPlacement.Screen Second = new(1920, 0, 2560, 1400, 1);

    private static WindowPlacement At(int x, int y, double width = 1000, double height = 700, bool maximized = false) =>
        new() { X = x, Y = y, Width = width, Height = height, Maximized = maximized };

    [Fact]
    public void A_place_on_a_screen_is_kept()
    {
        var fit = WindowPlacement.Fit(At(2000, 100, maximized: true), [Main, Second])!;

        Assert.Equal((2000, 100, 1000d, 700d, true), (fit.X, fit.Y, fit.Width, fit.Height, fit.Maximized));
    }

    [Fact]
    public void A_monitor_that_is_gone_means_the_default_place() =>
        Assert.Null(WindowPlacement.Fit(At(2000, 100), [Main]));

    [Fact]
    public void A_window_larger_than_the_screen_shrinks_to_it()
    {
        var fit = WindowPlacement.Fit(At(100, 50, 1900, 1000), [Main])!;

        Assert.Equal((0, 0, 1536d, 832d), (fit.X, fit.Y, fit.Width, fit.Height));
    }

    [Fact]
    public void A_window_partly_outside_comes_back()
    {
        var fit = WindowPlacement.Fit(At(-300, 600), [Main])!;

        Assert.Equal((0, 165), (fit.X, fit.Y)); // 1040 − 700 × 1.25
    }

    [Fact]
    public void Nothing_or_nonsense_saved_means_the_default_place()
    {
        Assert.Null(WindowPlacement.Fit(null, [Main]));
        Assert.Null(WindowPlacement.Fit(At(0, 0, 0, 0), [Main]));
        Assert.Null(WindowPlacement.Fit(At(0, 0, double.NaN), [Main]));
        Assert.Null(JsonSerializer.Deserialize<AppSettings>("{}")!.Window);
    }
}
