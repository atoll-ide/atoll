using Atoll.Core.Editing;
using Xunit;

namespace Atoll.Core.Tests;

public class ClosedTabsTests
{
    [Fact]
    public void LastClosedComesBackFirst_WithItsCaret()
    {
        var tabs = new ClosedTabs();
        tabs.Push(@"C:\a.cs", 10);
        tabs.Push(@"C:\b.cs", 20);
        Assert.Equal(new ClosedTab(@"C:\b.cs", 20), tabs.Pop(_ => true));
        Assert.Equal(new ClosedTab(@"C:\a.cs", 10), tabs.Pop(_ => true));
        Assert.Null(tabs.Pop(_ => true));
    }

    [Fact]
    public void SameFileTwice_IsKeptOnce_AtTheLatestPosition()
    {
        var tabs = new ClosedTabs();
        tabs.Push(@"C:\a.cs", 1);
        tabs.Push(@"C:\b.cs", 2);
        tabs.Push(@"c:\A.cs", 3);
        Assert.Equal(2, tabs.Count);
        Assert.Equal(3, tabs.Pop(_ => true)!.CaretOffset);
    }

    [Fact]
    public void DeletedFiles_AreSkipped()
    {
        var tabs = new ClosedTabs();
        tabs.Push(@"C:\kept.cs", 0);
        tabs.Push(@"C:\deleted.cs", 0);
        Assert.Equal(@"C:\kept.cs", tabs.Pop(p => p != @"C:\deleted.cs")!.Path);
        Assert.Equal(0, tabs.Count);
    }

    [Fact]
    public void KeepsAtMostCapacity_OldestGoFirst()
    {
        var tabs = new ClosedTabs();
        for (var i = 0; i < ClosedTabs.Capacity + 5; i++)
        {
            tabs.Push($@"C:\f{i}.cs", 0);
        }

        Assert.Equal(ClosedTabs.Capacity, tabs.Count);
        ClosedTab? last = null;
        while (tabs.Pop(_ => true) is { } t)
        {
            last = t;
        }

        Assert.Equal(@"C:\f5.cs", last!.Path);
    }

    [Fact]
    public void ReopenedByOtherMeans_IsForgotten()
    {
        var tabs = new ClosedTabs();
        tabs.Push(@"C:\a.cs", 0);
        tabs.Forget(@"c:\a.cs");
        Assert.Null(tabs.Pop(_ => true));
    }
}
