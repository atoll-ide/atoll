using Atoll.Core.Settings;
using Xunit;

namespace Atoll.Core.Tests;

public class PanelSideSettingsTests
{
    [Fact]
    public void A_panel_starts_on_its_default_side()
    {
        var settings = new AppSettings();

        Assert.False(settings.IsPanelOnRight("git", rightByDefault: false));
        Assert.True(settings.IsPanelOnRight("agents", rightByDefault: true));
    }

    [Fact]
    public void Only_a_move_away_from_the_default_is_remembered_and_wins()
    {
        var settings = new AppSettings();

        settings.RememberPanelSide("agents", right: false, rightByDefault: true);
        settings.RememberPanelSide("git", right: true, rightByDefault: false);

        Assert.False(settings.IsPanelOnRight("agents", rightByDefault: true));
        Assert.True(settings.IsPanelOnRight("git", rightByDefault: false));
        Assert.Equal(["agents"], settings.LeftPanels);
        Assert.Equal(["git"], settings.RightPanels);

        settings.RememberPanelSide("agents", right: true, rightByDefault: true);
        settings.RememberPanelSide("git", right: false, rightByDefault: false);

        Assert.Empty(settings.LeftPanels);
        Assert.Empty(settings.RightPanels);
        Assert.True(settings.IsPanelOnRight("agents", rightByDefault: true));
    }

    [Fact]
    public void A_panel_the_user_put_right_before_it_became_right_by_default_stays_right()
    {
        var settings = new AppSettings { RightPanels = ["sftp"] };

        Assert.True(settings.IsPanelOnRight("sftp", rightByDefault: true));
    }
}
