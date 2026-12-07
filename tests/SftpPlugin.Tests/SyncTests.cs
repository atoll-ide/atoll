using Atoll.Core.Files;
using SftpPlugin.Core;

namespace SftpPlugin.Tests;

public sealed class SyncTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ide-sync-" + Guid.NewGuid().ToString("N"));
    private readonly string _baseFile;
    private readonly FakeRemote _remote = new();
    private IgnoreRules _rules = IgnoreRules.None;
    private int _hashes;

    public SyncTests()
    {
        Directory.CreateDirectory(_root);
        _baseFile = Path.Combine(_root, "..", Path.GetFileName(_root) + ".base.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        try { File.Delete(_baseFile); } catch (IOException) { }
    }

    private string LocalPath(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text, DateTime? time = null)
    {
        var path = LocalPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var old = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        File.WriteAllText(path, text);
        // Make sure the time really moves even on a fast disk.
        File.SetLastWriteTimeUtc(path, time ?? (old == DateTime.MinValue ? DateTime.UtcNow.AddMinutes(-10) : old.AddSeconds(30)));
    }

    private string Read(string relative) => File.ReadAllText(LocalPath(relative));

    private async Task<SyncPlan> PlanAsync(SyncDirection direction = SyncDirection.Both)
    {
        var syncBase = SyncBase.Load(_baseFile);
        await using var connection = await _remote.ConnectAsync(default);
        var remote = await connection.ListAsync(_rules, default);
        var local = LocalFiles.Scan(_root, _rules);
        return SyncPlanner.Plan(syncBase.Snapshot(), local, remote, direction, _rules, connection.TimePrecision, path =>
        {
            _hashes++;
            return LocalFiles.HashOf(LocalPath(path));
        });
    }

    private async Task<SyncResult> RunAsync(IEnumerable<SyncAction> actions, bool allowDeletes = false, int parallel = 4, SyncPlan? plan = null)
    {
        var syncBase = SyncBase.Load(_baseFile);
        plan?.ApplyTouches(syncBase);
        var result = await new SyncExecutor(_root, syncBase, _remote) { AllowDeletes = allowDeletes, Parallel = parallel }
            .RunAsync(actions, null, default);
        syncBase.Save(_baseFile);
        return result;
    }

    private async Task<SyncResult> SyncAsync(SyncDirection direction = SyncDirection.Both, bool allowDeletes = false)
    {
        var plan = await PlanAsync(direction);
        return await RunAsync(plan.Actions, allowDeletes, plan: plan);
    }

    private static string Describe(SyncPlan plan) =>
        string.Join(", ", plan.Actions.Select(a => $"{a.Kind} {a.Path}" + (a.Conflict == ConflictKind.None ? "" : $" ({a.Conflict})")));

    [Fact]
    public async Task First_sync_sends_and_fetches_then_nothing_is_left()
    {
        Write("index.php", "<?php echo 1;");
        Write("css/site.css", "body{}");
        _remote.Put("wp-config.php", "<?php // server");

        var plan = await PlanAsync();
        Assert.Equal("Upload css/site.css, Upload index.php, Download wp-config.php", Describe(plan));

        var result = await RunAsync(plan.Actions);
        Assert.Empty(result.Failed);
        Assert.Equal("<?php echo 1;", _remote.Text("index.php"));
        Assert.Equal("body{}", _remote.Text("css/site.css"));
        Assert.Equal("<?php // server", Read("wp-config.php"));
        Assert.False(File.Exists(LocalPath("wp-config.php") + SyncPaths.TempSuffix));

        Assert.True((await PlanAsync()).IsEmpty);
    }

    [Fact]
    public async Task Only_the_changed_side_moves()
    {
        Write("a.txt", "one");
        Write("b.txt", "two");
        await SyncAsync();

        Write("a.txt", "one, edited here");
        _remote.Put("b.txt", "two, edited on the server");

        var plan = await PlanAsync();
        Assert.Equal("Upload a.txt, Download b.txt", Describe(plan));
        await RunAsync(plan.Actions);
        Assert.Equal("one, edited here", _remote.Text("a.txt"));
        Assert.Equal("two, edited on the server", Read("b.txt"));
        Assert.True((await PlanAsync()).IsEmpty);
    }

    [Fact]
    public async Task Server_clock_far_off_does_not_matter()
    {
        _remote.Now = DateTimeOffset.UtcNow.AddYears(5);
        Write("a.txt", "one");
        await SyncAsync();
        Assert.True((await PlanAsync()).IsEmpty);

        _remote.Now = DateTimeOffset.UtcNow.AddYears(-5);
        _remote.Put("a.txt", "server edit");
        Assert.Equal("Download a.txt", Describe(await PlanAsync()));
    }

    [Fact]
    public async Task Changed_on_both_sides_is_a_conflict()
    {
        Write("a.txt", "base");
        await SyncAsync();

        Write("a.txt", "local version");
        _remote.Put("a.txt", "the server's own version, longer");

        var plan = await PlanAsync();
        Assert.Equal("Conflict a.txt (BothChanged)", Describe(plan));
        var result = await RunAsync(plan.Actions);
        Assert.Single(result.Failed);
        Assert.Equal("local version", Read("a.txt"));
        Assert.Equal("the server's own version, longer", _remote.Text("a.txt"));

        await RunAsync([plan.Actions[0].Resolve(ConflictChoice.KeepRemote)]);
        Assert.Equal("the server's own version, longer", Read("a.txt"));
        Assert.True((await PlanAsync()).IsEmpty);
    }

    [Fact]
    public async Task Same_size_on_both_sides_is_verified_by_content()
    {
        Write("same.txt", "12345");
        Write("diff.txt", "abcde");
        _remote.Put("same.txt", "12345");
        _remote.Put("diff.txt", "ABCDE");

        var plan = await PlanAsync();
        Assert.Equal("Verify diff.txt (BothNew), Verify same.txt (BothNew)", Describe(plan));
        var result = await RunAsync(plan.Actions);
        Assert.Equal("diff.txt", Assert.Single(result.NewConflicts).Path);
        Assert.Equal(SyncActionKind.Conflict, result.NewConflicts[0].Kind);
        Assert.Equal("same.txt", Assert.Single(result.Done).Path);
        Assert.Equal("abcde", Read("diff.txt"));

        Assert.Equal("Verify diff.txt (BothNew)", Describe(await PlanAsync()));
    }

    [Fact]
    public async Task New_on_both_sides_with_different_size_is_a_conflict()
    {
        Write("a.txt", "local");
        _remote.Put("a.txt", "remote, longer");
        Assert.Equal("Conflict a.txt (BothNew)", Describe(await PlanAsync()));
    }

    [Fact]
    public async Task Touched_file_with_same_content_is_not_sent_and_hashed_once()
    {
        Write("a.txt", "content");
        await SyncAsync();

        File.SetLastWriteTimeUtc(LocalPath("a.txt"), DateTime.UtcNow);
        _hashes = 0;
        var plan = await PlanAsync();
        Assert.True(plan.IsEmpty);
        Assert.Equal(1, _hashes);
        Assert.Single(plan.TouchedLocal);
        await RunAsync(plan.Actions, plan: plan);

        _hashes = 0;
        Assert.True((await PlanAsync()).IsEmpty);
        Assert.Equal(0, _hashes);
    }

    [Fact]
    public async Task Deletions_need_permission()
    {
        Write("gone-here.txt", "1");
        Write("gone-there.txt", "2");
        await SyncAsync();

        File.Delete(LocalPath("gone-here.txt"));
        _remote.Files.TryRemove("gone-there.txt", out _);

        var plan = await PlanAsync();
        Assert.Equal("DeleteRemote gone-here.txt, DeleteLocal gone-there.txt", Describe(plan));

        var result = await RunAsync(plan.Actions);
        Assert.Equal(2, result.SkippedDeletes.Count);
        Assert.True(_remote.Files.ContainsKey("gone-here.txt"));
        Assert.True(File.Exists(LocalPath("gone-there.txt")));

        await RunAsync(plan.Actions, allowDeletes: true);
        Assert.False(_remote.Files.ContainsKey("gone-here.txt"));
        Assert.False(File.Exists(LocalPath("gone-there.txt")));
        Assert.True((await PlanAsync()).IsEmpty);
    }

    [Fact]
    public async Task Deleted_on_one_side_and_changed_on_the_other_is_a_conflict()
    {
        Write("a.txt", "1");
        Write("b.txt", "2");
        await SyncAsync();

        Write("a.txt", "1 changed here");
        _remote.Files.TryRemove("a.txt", out _);
        File.Delete(LocalPath("b.txt"));
        _remote.Put("b.txt", "2 changed there");

        var plan = await PlanAsync();
        Assert.Equal("Conflict a.txt (LocalChangedRemoteDeleted), Conflict b.txt (LocalDeletedRemoteChanged)", Describe(plan));

        Assert.Equal(SyncActionKind.Upload, plan.Actions[0].Resolve(ConflictChoice.KeepLocal).Kind);
        Assert.Equal(SyncActionKind.DeleteLocal, plan.Actions[0].Resolve(ConflictChoice.KeepRemote).Kind);
        Assert.Equal(SyncActionKind.DeleteRemote, plan.Actions[1].Resolve(ConflictChoice.KeepLocal).Kind);
        Assert.Equal(SyncActionKind.Download, plan.Actions[1].Resolve(ConflictChoice.KeepRemote).Kind);
    }

    [Fact]
    public async Task Gone_on_both_sides_is_forgotten()
    {
        Write("a.txt", "1");
        await SyncAsync();
        File.Delete(LocalPath("a.txt"));
        _remote.Files.TryRemove("a.txt", out _);

        var plan = await PlanAsync();
        Assert.Equal("Forget a.txt", Describe(plan));
        await RunAsync(plan.Actions);
        Assert.Equal(0, SyncBase.Load(_baseFile).Count);
    }

    [Fact]
    public async Task Excluded_files_are_left_alone_even_if_the_base_knows_them()
    {
        Write("wp-content/uploads/photo.jpg", "jpeg");
        Write("index.php", "x");
        await SyncAsync();

        _rules = new IgnoreRules(SyncDefaults.Common.Concat(SyncDefaults.WordPress));
        File.Delete(LocalPath("wp-content/uploads/photo.jpg"));
        _remote.Put("wp-content/uploads/new.jpg", "new");
        Write("node_modules/x/index.js", "js");

        var plan = await PlanAsync();
        Assert.True(plan.IsEmpty, Describe(plan));
        Assert.True(_remote.Files.ContainsKey("wp-content/uploads/photo.jpg"));
    }

    [Fact]
    public async Task Unsafe_server_names_never_reach_the_disk()
    {
        _remote.Put("../evil.txt", "x");
        _remote.Put("a/../../evil2.txt", "x");
        _remote.Put("c:evil.txt", "x");
        _remote.Put("a\\evil.txt", "x");
        _remote.Put("ok.txt", "fine");

        var plan = await PlanAsync();
        Assert.Equal("Download ok.txt", Describe(plan));
        Assert.Equal(4, plan.UnsafeRemotePaths.Count);
        await RunAsync(plan.Actions);
        Assert.False(File.Exists(Path.Combine(_root, "..", "evil.txt")));
        Assert.Throws<ArgumentException>(() => SyncPaths.ToLocal(_root, "../evil.txt"));
    }

    [Fact]
    public async Task One_way_sync_leaves_the_other_side_waiting()
    {
        Write("a.txt", "1");
        Write("b.txt", "2");
        await SyncAsync();
        Write("a.txt", "1 here");
        _remote.Put("b.txt", "2 there");

        Assert.Equal("Upload a.txt", Describe(await PlanAsync(SyncDirection.Upload)));
        Assert.Equal("Download b.txt", Describe(await PlanAsync(SyncDirection.Download)));

        await SyncAsync(SyncDirection.Upload);
        Assert.Equal("Download b.txt", Describe(await PlanAsync()));
    }

    [Fact]
    public async Task File_saved_after_the_preview_is_not_overwritten()
    {
        Write("a.txt", "1");
        await SyncAsync();
        _remote.Put("a.txt", "server");

        var plan = await PlanAsync();
        Write("a.txt", "saved in the editor meanwhile");
        var result = await RunAsync(plan.Actions);

        Assert.Contains("после предпросмотра", Assert.Single(result.Failed).Reason);
        Assert.Equal("saved in the editor meanwhile", Read("a.txt"));
    }

    [Fact]
    public async Task Fewer_connections_than_wanted_still_finishes()
    {
        for (var i = 0; i < 20; i++)
        {
            Write($"f{i}.txt", i.ToString());
        }

        _remote.MaxConnections = 1;
        var plan = await PlanAsync();
        var result = await RunAsync(plan.Actions, parallel: 4);
        Assert.Empty(result.Failed);
        Assert.Equal(20, _remote.Files.Count);
    }

    [Fact]
    public async Task Parallel_transfers_use_several_connections()
    {
        for (var i = 0; i < 40; i++)
        {
            Write($"f{i}.txt", i.ToString());
        }

        var plan = await PlanAsync();
        var result = await RunAsync(plan.Actions, parallel: 4);
        Assert.Empty(result.Failed);
        Assert.InRange(_remote.TotalConnections, 2, 5); // the plan's own listing + up to 4
        Assert.Equal(0, _remote.OpenConnections);
    }

    [Fact]
    public async Task A_failed_file_is_retried_next_time_the_rest_is_done()
    {
        Write("ok.txt", "1");
        Write("denied.txt", "2");
        _remote.FailOn.Add("denied.txt");

        var result = await SyncAsync();
        Assert.Equal("denied.txt", Assert.Single(result.Failed).Action.Path);
        Assert.Equal("Upload denied.txt", Describe(await PlanAsync()));
    }

    [Fact]
    public async Task Failed_download_keeps_the_old_file()
    {
        Write("a.txt", "old");
        await SyncAsync();
        _remote.Put("a.txt", "new");
        _remote.FailOn.Add("a.txt");

        var result = await SyncAsync();
        Assert.Single(result.Failed);
        Assert.Equal("old", Read("a.txt"));
        Assert.False(File.Exists(LocalPath("a.txt") + SyncPaths.TempSuffix));
    }

    [Fact]
    public async Task Downloaded_file_gets_the_server_time()
    {
        _remote.Put("a.txt", "x");
        await SyncAsync();
        Assert.Equal(_remote.Files["a.txt"].Modified.UtcDateTime, File.GetLastWriteTimeUtc(LocalPath("a.txt")));
    }

    [Theory]
    [InlineData("a/b.txt", true)]
    [InlineData("wp-content/themes/x/style.css", true)]
    [InlineData("", false)]
    [InlineData("/a", false)]
    [InlineData("a//b", false)]
    [InlineData("..", false)]
    [InlineData("a/../b", false)]
    [InlineData("a/./b", false)]
    [InlineData("c:x", false)]
    [InlineData("a\\b", false)]
    [InlineData("a.", false)]
    [InlineData("a /b", false)]
    [InlineData("a\tb", false)]
    public void Safe_paths(string path, bool safe) => Assert.Equal(safe, SyncPaths.IsSafe(path));

    [Fact]
    public void Remote_paths_join_the_root()
    {
        Assert.Equal("/var/www/a/b.txt", SyncPaths.ToRemote("/var/www/", "a/b.txt"));
        Assert.Equal("/a.txt", SyncPaths.ToRemote("/", "a.txt"));
        Assert.Equal("/", SyncPaths.ToRemote("", ""));
        Assert.Equal("public_html/a.txt", SyncPaths.ToRemote("public_html", "a.txt"));
    }
}
