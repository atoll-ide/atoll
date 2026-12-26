using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Atoll.Core.Files;

/// <summary>
/// Unsaved text of a file kept for after a crash, with how the file on disk looked then
/// (<see cref="DiskSize"/> -1: the file did not exist).
/// </summary>
public sealed record UnsavedBackup(string Path, string Text, long DiskSize, long DiskTicks, DateTime SavedUtc)
{
    /// <summary>The file on disk is no longer as it was when the edits were kept (someone else changed it).</summary>
    public bool DiskChanged
    {
        get
        {
            var info = new FileInfo(Path);
            return info.Exists
                ? DiskSize < 0 || info.Length != DiskSize || info.LastWriteTimeUtc.Ticks != DiskTicks
                : DiskSize >= 0;
        }
    }
}

/// <summary>The backups a crashed (or killed) IDE left: restore them, then <see cref="Discard"/>.</summary>
public sealed class OrphanBackups
{
    internal OrphanBackups(string folder, IReadOnlyList<UnsavedBackup> backups)
    {
        Folder = folder;
        Backups = backups;
    }

    public string Folder { get; }

    public IReadOnlyList<UnsavedBackup> Backups { get; }

    /// <summary>Deletes them (after they are restored: the restored edits are kept again by the running IDE).</summary>
    public void Discard()
    {
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again on the next start.
        }
    }
}

/// <summary>
/// Copies of unsaved edits, so a crash or a power cut does not lose them: every running IDE writes into its own
/// folder under <c>backups</c> and holds a lock file there while it runs. A folder whose lock is free belongs to
/// an IDE that is gone without closing properly: its copies are restored by the next start. Closing properly
/// (the user answered "save?") leaves nothing behind. Thread-safe: copies are written off the UI thread.
/// </summary>
public sealed class UnsavedBackups : IDisposable
{
    private const string LockName = "session.lock";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly object _gate = new();
    private readonly FileStream _lock;

    public UnsavedBackups(string root)
    {
        Root = root;
        Folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        _lock = new FileStream(Path.Combine(Folder, LockName), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>Where all IDEs keep their backups (%APPDATA%\Atoll\backups).</summary>
    public string Root { get; }

    /// <summary>This IDE's own folder.</summary>
    public string Folder { get; }

    /// <summary>Keeps the unsaved <paramref name="text"/> of a file (replacing the earlier copy), with the disk file's state now.</summary>
    public void Write(string path, string text) => Write(path, writer => writer.Write(text));

    /// <summary>
    /// Keeps a file's unsaved text written by <paramref name="writeText"/> (the editor writes its document piece by
    /// piece: a 50 MB file never becomes one 100 MB string).
    /// </summary>
    public void Write(string path, Action<TextWriter> writeText)
    {
        var info = new FileInfo(path);
        var meta = new Meta(path, info.Exists ? info.Length : -1, info.Exists ? info.LastWriteTimeUtc.Ticks : 0, DateTime.UtcNow);
        var key = Key(path);
        lock (_gate)
        {
            var textFile = Path.Combine(Folder, key + ".txt");
            var metaFile = Path.Combine(Folder, key + ".json");
            using (var writer = new StreamWriter(textFile + ".tmp", append: false, new UTF8Encoding(false), 1 << 16))
            {
                writeText(writer);
            }

            File.Move(textFile + ".tmp", textFile, overwrite: true);
            File.WriteAllText(metaFile + ".tmp", JsonSerializer.Serialize(meta, Json));
            File.Move(metaFile + ".tmp", metaFile, overwrite: true);
        }
    }

    /// <summary>The file was saved, or its edits were thrown away: no copy is needed.</summary>
    public void Delete(string path)
    {
        var key = Key(path);
        lock (_gate)
        {
            TryDelete(Path.Combine(Folder, key + ".json"));
            TryDelete(Path.Combine(Folder, key + ".txt"));
        }
    }

    /// <summary>Whether a copy of the file is kept now (for tests and the status line).</summary>
    public bool Has(string path) => File.Exists(Path.Combine(Folder, Key(path) + ".json"));

    /// <summary>
    /// Backups of IDEs that are gone (their lock is free), newest folder first. Folders of IDEs still running
    /// are left alone: their edits are theirs.
    /// </summary>
    /// <param name="include">Which folders (by name) to look at; null — all.</param>
    public IReadOnlyList<OrphanBackups> FindOrphans(Func<string, bool>? include = null)
    {
        var result = new List<(DateTime Time, OrphanBackups Orphan)>();
        if (!Directory.Exists(Root))
        {
            return [];
        }

        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            if (string.Equals(Path.GetFullPath(folder), Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase) || IsAlive(folder)
                || include?.Invoke(Path.GetFileName(folder)) == false)
            {
                continue;
            }

            var backups = Read(folder);
            if (backups.Count == 0)
            {
                if (!File.Exists(Path.Combine(folder, LockName)) && DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) < TimeSpan.FromMinutes(1))
                {
                    continue; // another window is starting: it has the folder and takes the lock now
                }

                new OrphanBackups(folder, backups).Discard(); // an empty folder of a properly closed or crashed IDE
                continue;
            }

            result.Add((Directory.GetLastWriteTimeUtc(folder), new OrphanBackups(folder, backups)));
        }

        return result.OrderByDescending(r => r.Time).Select(r => r.Orphan).ToList();
    }

    /// <summary>Closing properly: the user decided about every unsaved file, nothing is kept.</summary>
    public void Dispose()
    {
        _lock.Dispose();
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind: the next start finds it free and empty (or restores what is in it).
        }
    }

    private sealed record Meta(string Path, long DiskSize, long DiskTicks, DateTime SavedUtc);

    private static bool IsAlive(string folder)
    {
        var lockFile = Path.Combine(folder, LockName);
        if (!File.Exists(lockFile))
        {
            return false;
        }

        try
        {
            using var probe = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true; // held by a running IDE
        }
        catch (UnauthorizedAccessException)
        {
            return true; // not ours to take
        }
    }

    private static List<UnsavedBackup> Read(string folder)
    {
        var backups = new List<UnsavedBackup>();
        foreach (var metaFile in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                var meta = JsonSerializer.Deserialize<Meta>(File.ReadAllText(metaFile), Json);
                var textFile = Path.ChangeExtension(metaFile, ".txt");
                if (meta is null || !File.Exists(textFile))
                {
                    continue;
                }

                backups.Add(new UnsavedBackup(meta.Path, File.ReadAllText(textFile, Encoding.UTF8), meta.DiskSize, meta.DiskTicks, meta.SavedUtc));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // A half-written copy: skip it.
            }
        }

        return backups;
    }

    private static string Key(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())))[..32];

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
