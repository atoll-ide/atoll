using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Atoll.Core.Files;
using Xunit;

namespace Atoll.Core.Tests;

/// <summary>Watching the open folder for outside changes, and applying a new tree listing in place.</summary>
public sealed class FolderWatcherTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30); // a ceiling, not a delay (slow CI machines)
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ide-watch-{Guid.NewGuid():N}");

    public FolderWatcherTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        Directory.CreateDirectory(Path.Combine(_root, "node_modules"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Theory]
    [InlineData(@"a.txt", true)]
    [InlineData(@"src\new", true)]
    [InlineData(@"src\deep\file.cs", true)]
    [InlineData(@"node_modules", false)]
    [InlineData(@"node_modules\lib\index.js", false)]
    [InlineData(@".git\index.lock", false)]
    [InlineData(@"src\obj\Debug\x.dll", false)]
    [InlineData(@"src\Thumbs.db", false)]
    public void SkipsWhatTheTreeHides(string relative, bool matters)
    {
        Assert.Equal(matters, FolderWatcher.Matters(_root, Path.Combine(_root, relative)));
    }

    [Fact]
    public void OutsideTheRootDoesNotMatter()
    {
        Assert.False(FolderWatcher.Matters(_root, _root));
        Assert.False(FolderWatcher.Matters(_root, Path.Combine(Path.GetTempPath(), "other.txt")));
    }

    [Fact]
    public void ReportsCreatedDeletedAndRenamedOnceAfterABurst()
    {
        var count = 0;
        using var signal = new SemaphoreSlim(0);
        using var watcher = new FolderWatcher(_root, TimeSpan.FromMilliseconds(150));
        watcher.Changed += () =>
        {
            Interlocked.Increment(ref count);
            signal.Release();
        };

        for (var i = 0; i < 20; i++)
        {
            File.WriteAllText(Path.Combine(_root, "src", $"f{i}.txt"), "");
        }

        Assert.True(signal.Wait(Wait));
        Thread.Sleep(400);
        Assert.Equal(1, Volatile.Read(ref count));

        File.Move(Path.Combine(_root, "src", "f0.txt"), Path.Combine(_root, "src", "g0.txt"));
        Assert.True(signal.Wait(Wait));

        File.Delete(Path.Combine(_root, "src", "g0.txt"));
        Assert.True(signal.Wait(Wait));
    }

    [Fact]
    public void IgnoresContentChangesAndHiddenFolders()
    {
        var file = Path.Combine(_root, "a.txt");
        File.WriteAllText(file, "1");
        using var signal = new SemaphoreSlim(0);
        using var watcher = new FolderWatcher(_root, TimeSpan.FromMilliseconds(100));
        watcher.Changed += () => signal.Release();

        File.WriteAllText(file, "2");
        File.WriteAllText(Path.Combine(_root, "node_modules", "pkg.js"), "");

        Assert.False(signal.Wait(TimeSpan.FromMilliseconds(700)));
    }

    [Fact]
    public void ListSyncKeepsTheSameItems()
    {
        string a = "a", b = "b", c = "c", d = "d", e = "e";
        var list = new List<string> { a, b, c, d };
        var b2 = new string('b', 1); // equal text, another object: must replace b

        ListSync.Apply(list, new[] { a, b2, d, e });

        Assert.Equal(4, list.Count);
        Assert.Same(a, list[0]);
        Assert.Same(b2, list[1]);
        Assert.Same(d, list[2]);
        Assert.Same(e, list[3]);
    }

    [Fact]
    public void ListSyncHandlesEmptyAndInsertAtStart()
    {
        string a = "a", z = "z";
        var list = new List<string>();
        ListSync.Apply(list, new[] { a });
        Assert.Equal(new[] { a }, list);

        ListSync.Apply(list, new[] { z, a });
        Assert.Same(z, list[0]);
        Assert.Same(a, list[1]);

        ListSync.Apply(list, Array.Empty<string>());
        Assert.Empty(list);
    }
}
