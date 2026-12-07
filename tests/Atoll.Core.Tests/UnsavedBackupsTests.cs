using Atoll.Core.Files;

namespace Atoll.Core.Tests;

public sealed class UnsavedBackupsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-backups-" + Guid.NewGuid().ToString("N"));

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

    private string Root => Path.Combine(_root, "backups");

    private string File(string name, string text)
    {
        var path = Path.Combine(_root, "project", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_crashed_ide_leaves_its_edits_for_the_next_start()
    {
        var path = File("a.txt", "on disk");
        var crashed = new UnsavedBackups(Root);
        crashed.Write(path, "unsaved édits\nline 2");
        ReleaseLockAsIfTheProcessDied(crashed);

        using var next = new UnsavedBackups(Root);
        var orphan = next.FindOrphans().Single();
        var backup = orphan.Backups.Single();
        Assert.Equal(Path.GetFullPath(path), Path.GetFullPath(backup.Path));
        Assert.Equal("unsaved édits\nline 2", backup.Text);
        Assert.False(backup.DiskChanged);

        orphan.Discard();
        Assert.Empty(next.FindOrphans());
    }

    [Fact]
    public void A_running_ides_edits_are_not_taken_by_another()
    {
        var path = File("a.txt", "x");
        using var running = new UnsavedBackups(Root);
        running.Write(path, "theirs");

        using var other = new UnsavedBackups(Root);
        Assert.Empty(other.FindOrphans());
    }

    [Fact]
    public void Closing_properly_leaves_nothing()
    {
        var path = File("a.txt", "x");
        var store = new UnsavedBackups(Root);
        store.Write(path, "y");
        store.Dispose();

        using var next = new UnsavedBackups(Root);
        Assert.Empty(next.FindOrphans());
        Assert.Single(Directory.EnumerateDirectories(Root)); // only the new one
    }

    [Fact]
    public void Saved_or_discarded_files_have_no_copy()
    {
        var path = File("a.txt", "x");
        using var store = new UnsavedBackups(Root);
        store.Write(path, "y");
        Assert.True(store.Has(path));
        store.Write(path, "z"); // replaces
        store.Delete(path);
        Assert.False(store.Has(path));
    }

    [Fact]
    public void A_file_changed_on_disk_after_the_copy_is_noticed()
    {
        var path = File("a.txt", "x");
        var crashed = new UnsavedBackups(Root);
        crashed.Write(path, "mine");
        ReleaseLockAsIfTheProcessDied(crashed);
        System.IO.File.WriteAllText(path, "changed by someone else");

        using var next = new UnsavedBackups(Root);
        Assert.True(next.FindOrphans().Single().Backups.Single().DiskChanged);
    }

    [Fact]
    public void A_deleted_file_is_noticed()
    {
        var path = File("a.txt", "x");
        var crashed = new UnsavedBackups(Root);
        crashed.Write(path, "mine");
        ReleaseLockAsIfTheProcessDied(crashed);
        System.IO.File.Delete(path);

        using var next = new UnsavedBackups(Root);
        Assert.True(next.FindOrphans().Single().Backups.Single().DiskChanged);
    }

    [Fact]
    public void Empty_leftover_folders_are_cleaned()
    {
        var crashed = new UnsavedBackups(Root);
        ReleaseLockAsIfTheProcessDied(crashed);

        using var next = new UnsavedBackups(Root);
        Assert.Empty(next.FindOrphans());
        Assert.False(Directory.Exists(crashed.Folder));
    }

    /// <summary>A killed process frees its lock but deletes nothing.</summary>
    private static void ReleaseLockAsIfTheProcessDied(UnsavedBackups store)
    {
        var field = typeof(UnsavedBackups).GetField("_lock", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        ((FileStream)field.GetValue(store)!).Dispose();
    }
}
