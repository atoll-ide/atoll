using Atoll.Core.Settings;
using Xunit;

namespace Atoll.Core.Tests;

public class SplitLayoutTests
{
    [Fact]
    public void NoSplit_AllFilesOnTheLeft()
    {
        var (left, right) = SplitLayout.Read(["a", "b"], []);

        Assert.Equal(["a", "b"], left);
        Assert.Empty(right);
    }

    [Fact]
    public void RightFilesAreTheTailOfTheList()
    {
        var (left, right) = SplitLayout.Read(["a", "b", "c"], ["c"]);

        Assert.Equal(["a", "b"], left);
        Assert.Equal(["c"], right);
    }

    [Fact]
    public void FileInBothHalves_ListedTwice()
    {
        var (left, right) = SplitLayout.Read(["a", "b", "B", "c"], ["B", "c"]);

        Assert.Equal(["a", "b"], left);
        Assert.Equal(["B", "c"], right);
    }

    [Fact]
    public void OneFileInBothHalves()
    {
        var (left, right) = SplitLayout.Read(["a", "a"], ["a"]);

        Assert.Equal(["a"], left);
        Assert.Equal(["a"], right);
    }

    [Fact]
    public void OnlyRightFiles_NoSplit()
    {
        var (left, right) = SplitLayout.Read(["a", "b"], ["a", "b"]);

        Assert.Equal(["a", "b"], left);
        Assert.Empty(right);
    }

    [Fact]
    public void UnexpectedShape_RightFilesLeaveTheLeft()
    {
        // Edited by hand: the right files are not at the end.
        var (left, right) = SplitLayout.Read(["c", "a", "b"], ["c"]);

        Assert.Equal(["a", "b"], left);
        Assert.Equal(["c"], right);
    }

    [Fact]
    public void DuplicatesInOneHalf_Once()
    {
        var (left, right) = SplitLayout.Read(["a", "a", "b", "b"], ["b", "b"]);

        Assert.Equal(["a"], left);
        Assert.Equal(["b"], right);
    }
}
