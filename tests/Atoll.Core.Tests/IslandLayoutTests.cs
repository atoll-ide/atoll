using Atoll.Core.Settings;
using Xunit;

namespace Atoll.Core.Tests;

public class IslandLayoutTests
{
    [Fact]
    public void With_enough_room_the_islands_keep_the_users_widths()
    {
        Assert.Equal(new IslandLayout.Widths(260, 320), IslandLayout.Fit(1240, 260, 320, keepRight: false));
    }

    [Fact]
    public void A_narrower_window_narrows_the_islands_and_not_the_editor()
    {
        var fit = IslandLayout.Fit(960, 260, 320, keepRight: false);

        Assert.InRange(fit.Left, IslandLayout.MinLeft, 259);
        Assert.InRange(fit.Right, IslandLayout.MinRight, 319);
        Assert.Equal(IslandLayout.MinEditor, 960 - fit.Left - fit.Right - 2 * IslandLayout.Splitter, 3);
    }

    [Theory]
    [InlineData(false, 260, 0)]
    [InlineData(true, 0, 320)]
    public void When_both_do_not_fit_the_one_opened_last_stays(bool keepRight, double left, double right)
    {
        Assert.Equal(new IslandLayout.Widths(left, right), IslandLayout.Fit(810, 260, 320, keepRight));
    }

    [Fact]
    public void A_split_editor_keeps_more_room()
    {
        var fit = IslandLayout.Fit(1240, 260, 320, keepRight: false, IslandLayout.MinTwoEditors);
        Assert.Equal(new IslandLayout.Widths(260, 320), fit);

        fit = IslandLayout.Fit(1000, 260, 320, keepRight: false, IslandLayout.MinTwoEditors);
        Assert.Equal(new IslandLayout.Widths(260, 0), fit);
    }

    [Fact]
    public void One_island_is_never_folded()
    {
        Assert.Equal(IslandLayout.MinLeft, IslandLayout.Fit(500, 400, 0, keepRight: false).Left);
        Assert.Equal(IslandLayout.MinRight, IslandLayout.Fit(500, 0, 400, keepRight: false).Right);
    }

    [Fact]
    public void An_island_the_user_made_narrower_than_the_minimum_stays_so()
    {
        Assert.Equal(new IslandLayout.Widths(150, 0), IslandLayout.Fit(500, 150, 0, keepRight: false));
    }

    [Fact]
    public void Folded_islands_take_nothing() => Assert.Equal(default, IslandLayout.Fit(800, 0, 0, keepRight: true));
}
