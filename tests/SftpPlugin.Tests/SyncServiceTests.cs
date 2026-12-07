using Atoll.Core.Security;
using SftpPlugin.Core;

namespace SftpPlugin.Tests;

public sealed class SyncServiceTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "ide-sync-service-" + Guid.NewGuid().ToString("N"));
    private readonly string _site;
    private readonly FakeRemote _remote = new();
    private readonly SyncProfileStore _store;
    private readonly SyncService _service;
    private readonly SyncProfile _profile;

    public SyncServiceTests()
    {
        _site = Path.Combine(_data, "site");
        Directory.CreateDirectory(_site);
        _store = new SyncProfileStore(Path.Combine(_data, "plugin"));
        _profile = new SyncProfile { Name = "test", Host = "h", User = "u", LocalRoot = _site };
        _profile.Excludes.AddRange(SyncDefaults.WordPress);
        _store.Profiles.Add(_profile);
        _service = new SyncService(_store, _ => _remote);
    }

    public void Dispose()
    {
        try { Directory.Delete(_data, recursive: true); } catch (IOException) { }
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_site, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public async Task Compare_then_run_then_nothing_left_and_the_base_is_saved()
    {
        Write("index.php", "<?php");
        Write("wp-content/uploads/big.jpg", "jpeg"); // excluded by the WordPress rules
        Write("node_modules/x.js", "js"); // excluded by the common rules
        _remote.Put("robots.txt", "User-agent: *");

        var preview = await _service.CompareAsync(_profile, SyncDirection.Both, default);
        Assert.Equal(1, preview.LocalFiles);
        Assert.Equal(1, preview.RemoteFiles);
        Assert.Equal(["index.php", "robots.txt"], preview.Plan.Actions.Select(a => a.Path));

        var result = await _service.RunAsync(_profile, preview.Plan.Actions, allowDeletes: false, null, default);
        Assert.Equal("uploaded 1, downloaded 1", SyncService.Summary(result));
        Assert.True(File.Exists(_store.BaseFileOf(_profile)));
        Assert.False(_remote.Files.ContainsKey("wp-content/uploads/big.jpg"));

        Assert.True((await _service.CompareAsync(_profile, SyncDirection.Both, default)).Plan.IsEmpty);
    }

    [Fact]
    public async Task Base_is_saved_even_when_some_files_fail()
    {
        Write("a.txt", "1");
        Write("b.txt", "2");
        _remote.FailOn.Add("b.txt");

        var preview = await _service.CompareAsync(_profile, SyncDirection.Both, default);
        var result = await _service.RunAsync(_profile, preview.Plan.Actions, false, null, default);
        Assert.Equal("uploaded 1, errors 1", SyncService.Summary(result));
        Assert.Equal(["b.txt"], (await _service.CompareAsync(_profile, SyncDirection.Both, default)).Plan.Actions.Select(a => a.Path));
    }

    [Fact]
    public async Task Test_lists_only_the_root()
    {
        _remote.Put("a.txt", "1");
        _remote.Put("dir/b.txt", "2");
        Assert.Equal(1, await _service.TestAsync(_profile, default));
    }

    [Fact]
    public void Summary_of_nothing() => Assert.Equal("nothing to do", SyncService.Summary(new SyncResult()));

    [Fact]
    public void Session_password_wins_and_is_not_remembered()
    {
        var remembered = new MemorySecretStore();
        var secrets = new LayeredSecretStore(remembered);
        secrets.Set("k", "stored", remember: true);
        Assert.True(secrets.IsRemembered("k"));

        secrets.Set("k", "typed", remember: false);
        Assert.Equal("typed", secrets.Get("k"));
        Assert.Null(remembered.Get("k"));
        Assert.False(secrets.IsRemembered("k"));

        secrets.Delete("k");
        Assert.Null(secrets.Get("k"));
    }
}

public sealed class ConflictDiffTests
{
    private static byte[] B(string s) => System.Text.Encoding.UTF8.GetBytes(s);

    [Fact]
    public void Server_lines_are_minus_local_lines_are_plus()
    {
        var diff = SyncService.DiffText("wp-config.php", B("<?php\ndefine('DB', 'old');\n"), true, B("<?php\r\ndefine('DB', 'new');\r\n"), true);
        Assert.Equal("--- on the server: wp-config.php\n+++ yours: wp-config.php\n@@ -1,2 +1,2 @@\n <?php\n-define('DB', 'old');\n+define('DB', 'new');\n", diff);
    }

    [Fact]
    public void Missing_side_shows_the_whole_file()
    {
        var diff = SyncService.DiffText("a.txt", [], false, B("x\ny\n"), true);
        Assert.StartsWith("--- on the server: (no file)\n+++ yours: a.txt\n@@ -0,0 +1,2 @@", diff);
    }

    [Fact]
    public void Only_line_endings_differ() =>
        Assert.StartsWith("The text is the same", SyncService.DiffText("a.txt", B("a\nb\n"), true, B("a\r\nb\r\n"), true));

    [Fact]
    public void Binary_files_are_not_compared_by_lines() =>
        Assert.StartsWith("A binary file", SyncService.DiffText("logo.png", [0x89, 0x50, 0, 1], true, [0x89, 0x50, 0, 2], true));

    [Fact]
    public async Task Server_version_is_downloaded_into_memory_only()
    {
        var data = Path.Combine(Path.GetTempPath(), "ide-sync-diff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            File.WriteAllText(Path.Combine(data, "a.txt"), "mine\n");
            var remote = new FakeRemote();
            remote.Put("a.txt", "theirs\n");
            var store = new SyncProfileStore(Path.Combine(data, ".plugin"));
            var profile = new SyncProfile { LocalRoot = data, Host = "h", User = "u" };
            var service = new SyncService(store, _ => remote);
            var action = new SyncAction(SyncActionKind.Conflict, "a.txt", new FileState(5, default), new FileState(7, default), ConflictKind.BothChanged);

            var diff = await service.ConflictDiffAsync(profile, action, default);
            Assert.Contains("-theirs", diff);
            Assert.Contains("+mine", diff);
            Assert.Equal("mine\n", File.ReadAllText(Path.Combine(data, "a.txt")));
            Assert.Equal(["a.txt"], Directory.GetFiles(data).Select(Path.GetFileName));
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }
}
