using AgentsPlugin.Review;

namespace AgentsPlugin.Tests;

public sealed class ReviewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-review-" + Guid.NewGuid().ToString("N"));
    private readonly string _project;
    private readonly SnapshotStore _store;

    public ReviewTests()
    {
        _project = Path.Combine(_root, "project");
        Directory.CreateDirectory(_project);
        _store = new SnapshotStore(Path.Combine(_root, "store"), maxFileSize: 1024);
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

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_project, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>A write the snapshot sees even within the file system's time resolution.</summary>
    private string Rewrite(string relative, string text)
    {
        var path = Write(relative, text);
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(5));
        return path;
    }

    [Fact]
    public void Finds_added_modified_and_deleted_files_with_line_counts()
    {
        Write("a.txt", "one\ntwo\n");
        Write("b.txt", "keep\n");
        Write("sub/c.txt", "gone\n");
        var before = _store.Take(_project);

        Rewrite("a.txt", "one\nTWO\nthree\n");
        File.Delete(Path.Combine(_project, "sub", "c.txt"));
        Write("new.txt", "x\ny\n");
        var after = _store.Take(_project, before);

        var changes = TurnChanges.Compare(_store, before, after)!;
        Assert.Equal(["a.txt", "new.txt", Path.Combine("sub", "c.txt")], changes.Files.Select(f => f.Path));
        Assert.Equal([ChangeKind.Modified, ChangeKind.Added, ChangeKind.Deleted], changes.Files.Select(f => f.Kind));
        Assert.Equal(2, changes.Files[0].LinesAdded);
        Assert.Equal(1, changes.Files[0].LinesRemoved);
        Assert.Equal(2, changes.Files[1].LinesAdded);
        Assert.Equal(1, changes.Files[2].LinesRemoved);
        Assert.Contains("+TWO", changes.Diff(changes.Files[0]));
    }

    [Fact]
    public void Nothing_changed_gives_null_and_a_rewrite_with_the_same_text_is_no_change()
    {
        Write("a.txt", "same\n");
        var before = _store.Take(_project);
        Rewrite("a.txt", "same\n");
        Assert.Null(TurnChanges.Compare(_store, before, _store.Take(_project, before)));
    }

    [Fact]
    public void Revert_restores_content_deletes_new_files_and_brings_back_deleted_ones()
    {
        var a = Write("a.txt", "old\n");
        var c = Write("c.txt", "was here\n");
        var before = _store.Take(_project);
        Rewrite("a.txt", "new\n");
        var created = Write("dir/new.txt", "agent\n");
        File.Delete(c);
        var changes = TurnChanges.Compare(_store, before, _store.Take(_project, before))!;

        foreach (var file in changes.Files)
        {
            Assert.Equal(RevertResult.Done, changes.Revert(file));
            Assert.Equal(ChangeState.Reverted, file.State);
        }

        Assert.Equal("old\n", File.ReadAllText(a));
        Assert.Equal("was here\n", File.ReadAllText(c));
        Assert.False(File.Exists(created));
    }

    [Fact]
    public void Revert_refuses_a_file_changed_again_after_the_turn_unless_forced()
    {
        var a = Write("a.txt", "old\n");
        var before = _store.Take(_project);
        Rewrite("a.txt", "agent\n");
        var changes = TurnChanges.Compare(_store, before, _store.Take(_project, before))!;
        File.WriteAllText(a, "user edit after the turn\n");

        Assert.Equal(RevertResult.ChangedSince, changes.Revert(changes.Files[0]));
        Assert.Equal("user edit after the turn\n", File.ReadAllText(a));
        Assert.Equal(RevertResult.Done, changes.Revert(changes.Files[0], force: true));
        Assert.Equal("old\n", File.ReadAllText(a));
    }

    [Fact]
    public void Big_and_binary_files_are_seen_but_cannot_be_reverted()
    {
        Write("big.txt", new string('x', 2000)); // over the 1 KB limit of this store
        File.WriteAllBytes(Path.Combine(_project, "pic.bin"), [1, 0, 2, 0]);
        var before = _store.Take(_project);
        Assert.Null(before.Files["big.txt"].Hash);
        Assert.True(before.Files["pic.bin"].Binary);

        Rewrite("big.txt", new string('y', 2001));
        File.WriteAllBytes(Path.Combine(_project, "pic.bin"), [1, 0, 3, 0, 4]);
        var changes = TurnChanges.Compare(_store, before, _store.Take(_project, before))!;

        Assert.Equal(2, changes.Files.Count);
        Assert.All(changes.Files, f => Assert.False(f.CanRevert));
        Assert.Equal(RevertResult.NotKept, changes.Revert(changes.Files[0]));
        Assert.Contains("was not saved", changes.Diff(changes.Files[0]));
    }

    [Fact]
    public void Ignored_folders_are_skipped()
    {
        Write("node_modules/x/index.js", "1");
        Write(".git/config", "1");
        Write("src/a.cs", "1");
        Assert.Equal([Path.Combine("src", "a.cs")], _store.Take(_project).Files.Keys);
    }

    [Fact]
    public void Unchanged_files_are_not_read_again_and_the_last_snapshot_survives_a_restart()
    {
        Write("a.txt", "a\n");
        var first = _store.Take(_project);
        var size = _store.Size;

        // A new store over the same folder (the IDE restarted) knows the files from the saved index.
        var again = new SnapshotStore(_store.Folder, maxFileSize: 1024);
        var second = again.Take(_project);
        Assert.Equal(first.Files["a.txt"], second.Files["a.txt"]);
        Assert.Equal(size, again.Size);
    }

    [Fact]
    public void Prune_keeps_live_and_last_snapshots_only()
    {
        Write("a.txt", "v1\n");
        var v1 = _store.Take(_project);
        Rewrite("a.txt", "v2\n");
        var v2 = _store.Take(_project, v1);

        _store.Prune([v1.Files["a.txt"].Hash!]);
        Assert.NotNull(_store.Read(v1.Files["a.txt"].Hash!));
        Assert.NotNull(_store.Read(v2.Files["a.txt"].Hash!)); // the folder's last snapshot

        _store.Prune([]);
        Assert.Null(_store.Read(v1.Files["a.txt"].Hash!));
        Assert.NotNull(_store.Read(v2.Files["a.txt"].Hash!));
    }

    [Fact]
    public void A_full_store_keeps_watching_but_stops_keeping_content()
    {
        var store = new SnapshotStore(Path.Combine(_root, "tiny"), maxFileSize: 1024, maxSize: 1);
        Write("a.txt", "first\n");
        var before = store.Take(_project); // the first object fits (the store was empty)
        Write("b.txt", "second\n");
        var after = store.Take(_project, before);
        Assert.True(after.StoreFull);
        Assert.Null(after.Files["b.txt"].Hash);
        Assert.Equal(ChangeKind.Added, TurnChanges.Compare(store, before, after)!.Files.Single().Kind);
    }

    [Fact]
    public async Task Review_takes_snapshots_around_a_turn()
    {
        Write("a.txt", "old\n");
        var review = new TurnReview(_store);
        await review.WarmAsync(_project);
        var before = await review.BeginAsync(_project);
        Rewrite("a.txt", "new\n");
        var changes = await review.EndAsync(before!);
        Assert.Equal("a.txt", changes!.Files.Single().Path);
        Assert.Equal(RevertResult.Done, await review.RevertAsync(changes, changes.Files[0], force: false));
        Assert.Equal("old\n", File.ReadAllText(Path.Combine(_project, "a.txt")));
        Assert.Null(review.Problem);
    }

    [Fact]
    public void First_changed_line_points_at_the_change_in_the_new_text()
    {
        Write("a.txt", "1\n2\n3\n4\n5\n");
        Write("b.txt", "1\n2\n3\n4\n");
        var before = _store.Take(_project);
        Rewrite("a.txt", "1\n2\n3\nnew\n4\n5\n"); // inserted as the 4th line
        Rewrite("b.txt", "1\n2\n4\n"); // the 3rd line removed: the change sits where "4" is now
        Write("c.txt", "x\n");
        var changes = TurnChanges.Compare(_store, before, _store.Take(_project, before))!;

        Assert.Equal(3, changes.FirstChangedLine(changes.Files.Single(f => f.Path == "a.txt")));
        Assert.Equal(2, changes.FirstChangedLine(changes.Files.Single(f => f.Path == "b.txt")));
        Assert.Equal(0, changes.FirstChangedLine(changes.Files.Single(f => f.Path == "c.txt")));
    }

    [Fact]
    public void Decode_understands_byte_order_marks()
    {
        Assert.Equal("é", TurnChanges.Decode([0xEF, 0xBB, 0xBF, 0xC3, 0xA9]));
        Assert.Equal("é", TurnChanges.Decode([0xFF, 0xFE, 0xE9, 0x00]));
    }
}
