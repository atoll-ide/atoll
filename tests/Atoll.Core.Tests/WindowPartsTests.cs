using Atoll.Core.Commands;
using Xunit;
using static Atoll.Core.Commands.WindowPart;

namespace Atoll.Core.Tests;

public class WindowPartsTests
{
    [Fact]
    public void F6_goes_around_the_parts_that_are_shown()
    {
        var shown = new[] { TopBar, Left, Editor };
        Assert.Equal(Editor, WindowParts.Next(shown, Left, backward: false));
        Assert.Equal(TopBar, WindowParts.Next(shown, Editor, backward: false));
        Assert.Equal(Editor, WindowParts.Next(shown, TopBar, backward: true));
        Assert.Equal(Left, WindowParts.Next(shown, Editor, backward: true));
    }

    [Fact]
    public void Without_a_focus_it_starts_with_the_editor()
    {
        Assert.Equal(Editor, WindowParts.Next(new[] { TopBar, Editor }, null, backward: false));
        Assert.Equal(TopBar, WindowParts.Next(new[] { TopBar }, null, backward: false));
    }

    [Fact]
    public void Nowhere_to_go()
    {
        Assert.Null(WindowParts.Next(new[] { Editor }, Editor, backward: false));
        Assert.Null(WindowParts.Next(System.Array.Empty<WindowPart>(), null, backward: true));
    }
}
