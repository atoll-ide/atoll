using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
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
    public void ABurstIsReportedOnce()
    {
        // Timers the test fires itself: with real ones a slow CI machine paused inside the burst and split it.
        var time = new ManualTime();
        var count = 0;
        using var watcher = new FolderWatcher(_root, time: time);
        watcher.Changed += () => count++;
        var quiet = time.Timers[0];

        for (var i = 0; i < 20; i++)
        {
            File.WriteAllText(Path.Combine(_root, "src", $"f{i}.txt"), "");
        }

        Assert.True(SpinWait.SpinUntil(() => quiet.Started >= 20, Wait)); // every new file starts the wait again
        Assert.Equal(FolderWatcher.Delay, quiet.Due);
        Assert.Equal(0, count);
        quiet.Fire();
        Assert.Equal(1, count);
    }

    private sealed class ManualTime : TimeProvider
    {
        public List<ManualTimer> Timers { get; } = new();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(() => callback(state));
            Timers.Add(timer);
            return timer;
        }
    }

    private sealed class ManualTimer(Action callback) : ITimer
    {
        private int _started;

        public int Started => Volatile.Read(ref _started);

        public TimeSpan Due { get; private set; }

        public void Fire() => callback();

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Due = dueTime;
            Interlocked.Increment(ref _started);
            return true;
        }

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void ReportsCreatedRenamedAndDeleted()
    {
        using var signal = new SemaphoreSlim(0);
        using var watcher = new FolderWatcher(_root, TimeSpan.FromMilliseconds(100));
        watcher.Changed += () => signal.Release();

        File.WriteAllText(Path.Combine(_root, "src", "f0.txt"), "");
        Assert.True(signal.Wait(Wait));

        File.Move(Path.Combine(_root, "src", "f0.txt"), Path.Combine(_root, "src", "g0.txt"));
        Assert.True(signal.Wait(Wait));

        File.Delete(Path.Combine(_root, "src", "g0.txt"));
        Assert.True(signal.Wait(Wait));
    }

    [Fact]
    public void TreeChangesIgnoreContentChangesAndHiddenFolders()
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
    public void ContentChangesComeApart_AndNotFromHiddenFolders()
    {
        var file = Path.Combine(_root, "src", "a.cs");
        File.WriteAllText(file, "1");
        using var content = new SemaphoreSlim(0);
        using var watcher = new FolderWatcher(_root, TimeSpan.FromMilliseconds(100));
        watcher.ContentChanged += () => content.Release();

        File.WriteAllText(Path.Combine(_root, "node_modules", "pkg.js"), "x");
        Assert.False(content.Wait(TimeSpan.FromMilliseconds(700)));

        File.WriteAllText(file, "22");
        Assert.True(content.Wait(Wait));
    }

    [Fact]
    public void A_stamp_changes_when_the_file_is_written()
    {
        var file = Path.Combine(_root, "s.txt");
        Assert.Null(FileStamp.Of(file));
        File.WriteAllText(file, "one");
        var first = FileStamp.Of(file);
        Assert.Equal(first, FileStamp.Of(file));

        File.WriteAllText(file, "three");
        Assert.NotEqual(first, FileStamp.Of(file));
    }

    [Theory]
    [InlineData("abc", "abc", 3, 0, "")]
    [InlineData("hello world", "hello brave world", 6, 0, "brave ")]
    [InlineData("a\r\nb\r\nc", "a\r\nX\r\nc", 3, 1, "X")]
    [InlineData("one", "", 0, 3, "")]
    [InlineData("", "new", 0, 0, "new")]
    [InlineData("aaa", "aaaa", 3, 0, "a")]
    public void Only_the_part_that_differs_is_replaced(string before, string after, int offset, int length, string text)
    {
        var change = TextChange.Between(before, after);
        Assert.Equal((offset, length, text), change);
        Assert.Equal(after, before[..change.Offset] + change.Text + before[(change.Offset + change.Length)..]);
    }

    [Fact]
    public void A_line_break_pair_is_not_split()
    {
        // "\r\n" → "\n": the pair is replaced as a whole, not its "\r" alone.
        const string before = "a\r\nb";
        var change = TextChange.Between(before, "a\nb");
        Assert.Equal("a\nb", before[..change.Offset] + change.Text + before[(change.Offset + change.Length)..]);
        Assert.Equal(1, change.Offset);
        Assert.Equal(2, change.Length);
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
