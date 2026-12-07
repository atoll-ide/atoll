using SftpPlugin.Core;

namespace SftpPlugin.Tests;

/// <summary>Uploads on save: only what the server did not change, nothing deleted, one kept connection.</summary>
public sealed class SaveUploadTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "ide-save-upload-" + Guid.NewGuid().ToString("N"));
    private readonly string _site;
    private readonly FakeRemote _remote = new();
    private readonly SyncProfileStore _store;
    private readonly SyncService _service;
    private readonly SyncProfile _profile;

    public SaveUploadTests()
    {
        _site = Path.Combine(_data, "site");
        Directory.CreateDirectory(_site);
        _store = new SyncProfileStore(Path.Combine(_data, "plugin"));
        _profile = new SyncProfile { Name = "test", Host = "h", User = "u", LocalRoot = _site, UploadOnSave = true };
        _store.Profiles.Add(_profile);
        _service = new SyncService(_store, _ => _remote);
    }

    public void Dispose()
    {
        try { Directory.Delete(_data, recursive: true); } catch (IOException) { }
    }

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_site, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private Task<SaveUploadResult> Saved(params string[] files) => _service.UploadSavedAsync(_profile, files, _remote, default);

    private async Task SyncAll()
    {
        var preview = await _service.CompareAsync(_profile, SyncDirection.Both, default);
        await _service.RunAsync(_profile, preview.Plan.Actions, false, null, default);
    }

    [Fact]
    public async Task New_file_is_sent_and_recorded_in_the_base()
    {
        var file = Write("css/style.css", "body {}");

        var result = await Saved(file);

        Assert.Equal(["css/style.css"], result.Uploaded);
        Assert.Equal("body {}", _remote.Text("css/style.css"));
        Assert.True((await _service.CompareAsync(_profile, SyncDirection.Both, default)).Plan.IsEmpty);
    }

    [Fact]
    public async Task Edited_file_is_sent_when_the_server_did_not_change_it()
    {
        var file = Write("index.php", "<?php");
        await SyncAll();

        Write("index.php", "<?php echo 1;");
        var result = await Saved(file);

        Assert.Equal(["index.php"], result.Uploaded);
        Assert.Equal("<?php echo 1;", _remote.Text("index.php"));
    }

    [Fact]
    public async Task File_changed_on_the_server_too_is_not_sent()
    {
        var file = Write("index.php", "<?php");
        await SyncAll();

        _remote.Put("index.php", "<?php // edited in the hosting panel");
        Write("index.php", "<?php echo 1;");
        var result = await Saved(file);

        Assert.Empty(result.Uploaded);
        Assert.Equal(ConflictKind.BothChanged, Assert.Single(result.Conflicts).Conflict);
        Assert.Equal("<?php // edited in the hosting panel", _remote.Text("index.php"));
    }

    [Fact]
    public async Task File_deleted_on_the_server_is_not_sent_back()
    {
        var file = Write("old.php", "<?php");
        await SyncAll();

        _remote.Files.TryRemove("old.php", out _);
        Write("old.php", "<?php echo 2;");
        var result = await Saved(file);

        Assert.Equal(ConflictKind.LocalChangedRemoteDeleted, Assert.Single(result.Conflicts).Conflict);
        Assert.False(_remote.Files.ContainsKey("old.php"));
    }

    [Fact]
    public async Task Never_compared_file_on_the_server_is_a_conflict_unless_it_is_the_same()
    {
        _remote.Put("a.txt", "server text, longer");
        _remote.Put("b.txt", "same");
        var a = Write("a.txt", "mine");
        var b = Write("b.txt", "same");

        var result = await Saved(a, b);

        Assert.Equal(["a.txt"], result.Conflicts.Select(c => c.Path));
        Assert.Equal(ConflictKind.BothNew, result.Conflicts[0].Conflict);
        Assert.Equal(["b.txt"], result.Same);
        Assert.Equal("server text, longer", _remote.Text("a.txt"));
    }

    [Fact]
    public async Task Only_saved_files_go_and_nothing_is_deleted()
    {
        var kept = Write("kept.txt", "1");
        Write("gone.txt", "2");
        await SyncAll();

        File.Delete(Path.Combine(_site, "gone.txt"));
        Write("other.txt", "not saved in the editor");
        Write("kept.txt", "1 changed");
        var result = await Saved(kept);

        Assert.Equal(["kept.txt"], result.Uploaded);
        Assert.True(_remote.Files.ContainsKey("gone.txt"));
        Assert.False(_remote.Files.ContainsKey("other.txt"));
    }

    [Fact]
    public async Task Excluded_and_outside_files_do_not_even_connect()
    {
        var excluded = Write("node_modules/x.js", "js");
        var outside = Path.Combine(_data, "elsewhere.txt");
        File.WriteAllText(outside, "x");

        var result = await Saved(excluded, outside, Path.Combine(_site, "missing.txt"));

        Assert.Empty(result.Uploaded);
        Assert.Equal(0, _remote.TotalConnections);
    }

    [Fact]
    public async Task Upload_failure_is_reported_and_the_file_stays_pending()
    {
        var file = Write("a.txt", "1");
        _remote.FailOn.Add("a.txt");

        var result = await Saved(file);

        Assert.Equal("a.txt", Assert.Single(result.Failed).Action.Path);
        _remote.FailOn.Clear();
        Assert.Equal(["a.txt"], (await Saved(file)).Uploaded);
    }

    [Fact]
    public async Task Kept_connection_is_reused_then_closed_when_idle()
    {
        await using var connector = new ReusableConnector(_remote, TimeSpan.FromMilliseconds(150));
        var a = Write("a.txt", "1");
        var b = Write("b.txt", "2");

        await _service.UploadSavedAsync(_profile, [a], connector, default);
        await _service.UploadSavedAsync(_profile, [b], connector, default);

        Assert.Equal(1, _remote.TotalConnections);
        Assert.True(connector.HasIdleConnection);
        for (var i = 0; i < 50 && _remote.OpenConnections > 0; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(0, _remote.OpenConnections);
        Assert.False(connector.HasIdleConnection);
    }

    [Fact]
    public async Task Connection_that_failed_is_not_reused()
    {
        await using var connector = new ReusableConnector(_remote, TimeSpan.FromMinutes(1));
        var a = Write("a.txt", "1");
        _remote.FailOn.Add("a.txt");

        await _service.UploadSavedAsync(_profile, [a], connector, default);
        Assert.False(connector.HasIdleConnection);
        Assert.Equal(0, _remote.OpenConnections);

        _remote.FailOn.Clear();
        await _service.UploadSavedAsync(_profile, [a], connector, default);
        Assert.True(connector.HasIdleConnection);
        Assert.Equal(1, _remote.OpenConnections);
    }

    [Fact]
    public void Status_line_texts()
    {
        var uploaded = new SaveUploadResult();
        uploaded.Uploaded.Add("css/style.css");
        Assert.Equal("↑ Отправлено на «test»: style.css (120 мс)", SaveUploader.Describe(_profile, uploaded, TimeSpan.FromMilliseconds(120)));

        var conflict = new SaveUploadResult();
        conflict.Conflicts.Add(new SyncAction(SyncActionKind.Conflict, "wp-config.php", null, null, ConflictKind.BothChanged));
        Assert.Equal("wp-config.php не отправлен на «test»: изменён и на сервере. «Сервер» → «Сравнить», чтобы решить.", SaveUploader.Describe(_profile, conflict, TimeSpan.Zero));

        Assert.Null(SaveUploader.Describe(_profile, new SaveUploadResult(), TimeSpan.Zero));
    }
}
