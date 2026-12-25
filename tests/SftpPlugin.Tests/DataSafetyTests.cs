using Atoll.Core.Files;
using SftpPlugin.Core;

namespace SftpPlugin.Tests;

/// <summary>Cases where a sync could destroy a file nobody asked to destroy.</summary>
public sealed class DataSafetyTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "ide-sync-safety-" + Guid.NewGuid().ToString("N"));
    private readonly string _site;
    private readonly FakeRemote _remote = new();
    private readonly SyncProfileStore _store;
    private readonly SyncService _service;
    private readonly SyncProfile _profile;

    public DataSafetyTests()
    {
        _site = Path.Combine(_data, "site");
        Directory.CreateDirectory(_site);
        _store = new SyncProfileStore(Path.Combine(_data, "plugin"));
        _profile = new SyncProfile { Name = "test", Host = "h", User = "u", LocalRoot = _site };
        _store.Profiles.Add(_profile);
        _service = new SyncService(_store, _ => _remote);
    }

    public void Dispose()
    {
        // Links first: a recursive delete must not follow them.
        foreach (var dir in Directory.EnumerateDirectories(_site).Where(d => new DirectoryInfo(d).LinkTarget is not null).ToList())
        {
            Directory.Delete(dir);
        }

        try { Directory.Delete(_data, recursive: true); } catch (IOException) { }
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_site, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private async Task<SyncPlan> PlanAsync() => (await _service.CompareAsync(_profile, SyncDirection.Both, default)).Plan;

    private async Task SyncAsync()
    {
        var result = await _service.RunAsync(_profile, (await PlanAsync()).Actions, true, null, default);
        Assert.Empty(result.Failed);
        Assert.Empty(result.NewConflicts);
    }

    [Fact]
    public async Task A_file_changed_on_the_server_after_the_preview_is_not_overwritten()
    {
        Write("a.php", "one");
        await SyncAsync();
        Write("a.php", "mine, longer");
        var plan = await PlanAsync();
        _remote.Put("a.php", "a colleague's fix");

        var result = await _service.RunAsync(_profile, plan.Actions, true, null, default);

        Assert.Equal(ConflictKind.BothChanged, Assert.Single(result.NewConflicts).Conflict);
        Assert.Equal("a colleague's fix", _remote.Text("a.php"));

        // The conflict carries the server's present state: the user's choice now goes through.
        var chosen = await _service.RunAsync(_profile, [result.NewConflicts[0].Resolve(ConflictChoice.KeepLocal)], true, null, default);
        Assert.Single(chosen.Done);
        Assert.Equal("mine, longer", _remote.Text("a.php"));
    }

    [Fact]
    public async Task A_file_that_appeared_on_the_server_after_the_preview_is_not_overwritten()
    {
        Write("new.php", "mine");
        var plan = await PlanAsync();
        _remote.Put("new.php", "theirs");

        var result = await _service.RunAsync(_profile, plan.Actions, true, null, default);

        Assert.Equal(ConflictKind.BothNew, Assert.Single(result.NewConflicts).Conflict);
        Assert.Equal("theirs", _remote.Text("new.php"));
    }

    [Fact]
    public async Task A_file_changed_on_the_server_after_the_preview_is_not_deleted()
    {
        Write("a.php", "one");
        Write("b.php", "two");
        await SyncAsync();
        File.Delete(Path.Combine(_site, "a.php"));
        File.Delete(Path.Combine(_site, "b.php"));
        var plan = await PlanAsync();
        _remote.Put("a.php", "still needed");

        var result = await _service.RunAsync(_profile, plan.Actions, true, null, default);

        Assert.Equal(ConflictKind.LocalDeletedRemoteChanged, Assert.Single(result.NewConflicts).Conflict);
        Assert.Equal(["a.php"], _remote.Files.Keys);
    }

    [Fact]
    public async Task A_profile_pointed_elsewhere_does_not_take_the_other_folder_for_deleted()
    {
        Write("a.php", "one");
        await SyncAsync();
        var places = _profile.Places;
        _profile.RemoteRoot = "/other";
        Assert.NotEqual(places, _profile.Places);
        _remote.Files.Clear();
        Assert.Equal(SyncActionKind.DeleteLocal, Assert.Single((await PlanAsync()).Actions).Kind); // what the old base says

        _store.ForgetBase(_profile);

        Assert.Equal(SyncActionKind.Upload, Assert.Single((await PlanAsync()).Actions).Kind);
        _store.ForgetBase(_profile); // nothing there: not an error
    }

    [Fact]
    public async Task A_folder_that_became_a_link_is_not_deleted_on_the_server()
    {
        Write("theme/style.css", "body {}");
        Write("index.php", "<?php");
        await SyncAsync();
        var elsewhere = Path.Combine(_data, "elsewhere");
        Directory.Move(Path.Combine(_site, "theme"), elsewhere);
        if (!TryJunction(Path.Combine(_site, "theme"), elsewhere))
        {
            return;
        }

        var plan = await PlanAsync();

        Assert.Empty(plan.Actions);
        Assert.Equal(["theme/style.css"], plan.NotSeen);
    }

    /// <summary>A junction needs no administrator rights, unlike a symbolic link.</summary>
    private static bool TryJunction(string link, string target)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/d", "/c", "mklink", "/J", link, target])
        { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        process.WaitForExit();
        return process.ExitCode == 0;
    }

    [Fact]
    public void A_folder_that_cannot_be_read_is_unknown_not_empty()
    {
        var state = new FileState(1, DateTimeOffset.UnixEpoch);
        var known = new Dictionary<string, BaseEntry>
        {
            ["secret/a.txt"] = new() { LocalSize = 1, RemoteSize = 1, RemoteModified = state.Modified, LocalModified = state.Modified },
            ["secrets.txt"] = new() { LocalSize = 1, RemoteSize = 1, RemoteModified = state.Modified, LocalModified = state.Modified },
        };
        var remote = new Dictionary<string, FileState> { ["secret/a.txt"] = state, ["secret/new.txt"] = state, ["secrets.txt"] = state };

        var plan = SyncPlanner.Plan(known, new Dictionary<string, FileState>(), remote, SyncDirection.Both, IgnoreRules.None, TimeSpan.FromSeconds(1), _ => null, ["secret"]);

        Assert.Equal("secrets.txt", Assert.Single(plan.Actions).Path); // only a name that starts the same
        Assert.Equal(["secret/a.txt"], plan.NotSeen);
    }

    [Fact]
    public void The_root_has_to_be_readable()
    {
        Assert.ThrowsAny<IOException>(() => LocalFiles.Scan(Path.Combine(_data, "no such folder"), IgnoreRules.None));
    }

    [Fact]
    public async Task Server_names_that_differ_only_in_case_are_left_alone()
    {
        _remote.Put("Readme.txt", "one");
        _remote.Put("readme.txt", "two");
        _remote.Put("Img/a.png", "a");
        _remote.Put("img/b.png", "b");
        _remote.Put("ok/c.txt", "c");
        _remote.Put("ok/d.txt", "d");

        var plan = await PlanAsync();

        Assert.Equal(["ok/c.txt", "ok/d.txt"], plan.Actions.Select(a => a.Path));
        Assert.Equal(4, plan.UnsafeRemotePaths.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failed_replacement_leaves_the_old_file(bool fails)
    {
        var files = new Dictionary<string, string> { ["a"] = "old", ["a.tmp"] = "new", [RemoteReplace.BackupOf("a")] = "stale" };
        Task Rename(string from, string to)
        {
            if (fails && from == "a.tmp" || files.ContainsKey(to))
            {
                throw new IOException("refused");
            }

            files[to] = files[from];
            files.Remove(from);
            return Task.CompletedTask;
        }

        Task Delete(string path) => files.Remove(path) ? Task.CompletedTask : throw new IOException("no such file");

        var replacing = RemoteReplace.ViaBackupAsync("a.tmp", "a", Rename, Delete);
        if (fails)
        {
            await Assert.ThrowsAsync<IOException>(() => replacing);
            Assert.Equal("old", files["a"]);
        }
        else
        {
            await replacing;
            Assert.Equal("new", Assert.Single(files).Value);
        }
    }
}
