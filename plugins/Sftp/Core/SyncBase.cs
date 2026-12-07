using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SftpPlugin.Core;

/// <summary>Size and time of a file on one side, as that side reports it.</summary>
public readonly record struct FileState(long Size, DateTimeOffset Modified);

/// <summary>Both sides of a file right after it was last synced.</summary>
public sealed class BaseEntry
{
    public long LocalSize { get; set; }
    public DateTimeOffset LocalModified { get; set; }

    /// <summary>SHA-256 of the content (hex), to tell a touched file from a changed one.</summary>
    public string LocalHash { get; set; } = "";

    public long RemoteSize { get; set; }
    public DateTimeOffset RemoteModified { get; set; }

    public FileState Local => new(LocalSize, LocalModified);
    public FileState Remote => new(RemoteSize, RemoteModified);
}

/// <summary>
/// What both sides looked like after the last sync, per file. Each side is compared only with its
/// own past state, so the client's and the server's clocks never meet and may disagree freely.
/// Thread-safe: transfers running in parallel update it.
/// </summary>
public sealed class SyncBase
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private readonly object _lock = new();
    private readonly Dictionary<string, BaseEntry> _files;
    private bool _dirty;

    public SyncBase() : this(new Dictionary<string, BaseEntry>(StringComparer.Ordinal))
    {
    }

    private SyncBase(Dictionary<string, BaseEntry> files) => _files = files;

    public int Count
    {
        get { lock (_lock) { return _files.Count; } }
    }

    public bool IsDirty
    {
        get { lock (_lock) { return _dirty; } }
    }

    public BaseEntry? Get(string path)
    {
        lock (_lock)
        {
            return _files.TryGetValue(path, out var entry) ? entry : null;
        }
    }

    /// <summary>A copy of all entries, for planning.</summary>
    public IReadOnlyDictionary<string, BaseEntry> Snapshot()
    {
        lock (_lock)
        {
            return new Dictionary<string, BaseEntry>(_files, StringComparer.Ordinal);
        }
    }

    public void Set(string path, FileState local, string localHash, FileState remote)
    {
        lock (_lock)
        {
            _files[path] = new BaseEntry
            {
                LocalSize = local.Size,
                LocalModified = local.Modified,
                LocalHash = localHash,
                RemoteSize = remote.Size,
                RemoteModified = remote.Modified,
            };
            _dirty = true;
        }
    }

    /// <summary>The local file was touched but its content is the same: remember the new time.</summary>
    public void TouchLocal(string path, DateTimeOffset modified)
    {
        lock (_lock)
        {
            if (_files.TryGetValue(path, out var entry))
            {
                entry.LocalModified = modified;
                _dirty = true;
            }
        }
    }

    public void Remove(string path)
    {
        lock (_lock)
        {
            _dirty |= _files.Remove(path);
        }
    }

    /// <summary>Reads the base; a missing file is an empty base (first sync).</summary>
    public static SyncBase Load(string file)
    {
        if (!File.Exists(file))
        {
            return new SyncBase();
        }

        var data = JsonSerializer.Deserialize<Dictionary<string, BaseEntry>>(File.ReadAllText(file), JsonOptions);
        return new SyncBase(new Dictionary<string, BaseEntry>(data ?? new(), StringComparer.Ordinal));
    }

    /// <summary>Writes a temporary file and then replaces the old one: a crash never leaves half a base.</summary>
    public void Save(string file)
    {
        string json;
        lock (_lock)
        {
            json = JsonSerializer.Serialize(_files.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value), JsonOptions);
            _dirty = false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, file, overwrite: true);
    }
}
