using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Atoll.Core.Files;

namespace AgentsPlugin.Review;

/// <summary>
/// One file in a snapshot: its size and last write time, and the hash of its content when the content is
/// kept in the store (null: too big, binary, or the store was full — the change is seen but cannot be undone).
/// </summary>
public sealed record SnapshotEntry(long Size, long WriteTicks, string? Hash, bool Binary = false);

/// <summary>The files of a folder at one moment, by path relative to the folder.</summary>
public sealed class FolderSnapshot
{
    public FolderSnapshot(string root, Dictionary<string, SnapshotEntry> files, bool truncated, bool storeFull)
    {
        Root = root;
        Files = files;
        Truncated = truncated;
        StoreFull = storeFull;
    }

    public string Root { get; }

    public IReadOnlyDictionary<string, SnapshotEntry> Files { get; }

    /// <summary>The folder has more than <see cref="SnapshotStore.MaxFiles"/> files: the rest is not watched.</summary>
    public bool Truncated { get; }

    /// <summary>Some changed files were not kept: the store reached its size limit.</summary>
    public bool StoreFull { get; }
}

/// <summary>
/// Keeps the content of project files before and after an agent's turn so its changes can be shown and
/// undone. Content is stored once per hash, so a snapshot costs only the files that changed since the
/// previous one: the first turn in a folder copies its text files, the next ones almost nothing. Files bigger
/// than <see cref="MaxFileSize"/> and binary files are watched by size and time only.
/// <para>
/// The content of one snapshot goes into one pack file (each object gzipped on its own, found by offset),
/// not a file per object: thousands of small new files are slow on Windows (each is scanned by the
/// antivirus — the first snapshot of 16 600 files took minutes that way, seconds in a pack).
/// </para>
/// Not thread-safe: one snapshot at a time.
/// </summary>
public sealed class SnapshotStore
{
    public const int MaxFiles = 100_000;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly string _packs;
    private readonly string _indexes;
    private readonly string _objectsFile;
    private Dictionary<string, ObjectRef>? _objects;

    public SnapshotStore(string folder, long maxFileSize = 2 * 1024 * 1024, long maxSize = 500L * 1024 * 1024)
    {
        Folder = folder;
        MaxFileSize = maxFileSize;
        MaxSize = maxSize;
        _packs = Path.Combine(folder, "packs");
        _indexes = Path.Combine(folder, "index");
        _objectsFile = Path.Combine(folder, "objects.json");
    }

    public string Folder { get; }

    public long MaxFileSize { get; }

    /// <summary>The store's limit on disk (compressed content).</summary>
    public long MaxSize { get; }

    /// <summary>What the kept content takes (compressed).</summary>
    public long Size => Objects.Values.Sum(o => (long)o.Length);

    /// <summary>Where one object is: its pack, offset and compressed length.</summary>
    private sealed record ObjectRef(string Pack, long Offset, int Length);

    private Dictionary<string, ObjectRef> Objects => _objects ??= LoadObjects();

    /// <summary>
    /// Takes a snapshot of <paramref name="root"/>. Files whose size and time match <paramref name="previous"/>
    /// keep its hash without being read; without a previous snapshot the last one saved for the folder is used.
    /// The result is saved as the folder's last snapshot.
    /// </summary>
    public FolderSnapshot Take(string root, FolderSnapshot? previous = null, CancellationToken cancellationToken = default)
    {
        root = Path.GetFullPath(root);
        previous ??= LoadLast(root);
        var known = previous?.Files;
        var files = new Dictionary<string, SnapshotEntry>(StringComparer.OrdinalIgnoreCase);
        var truncated = false;
        var full = false;
        var size = Size;
        using var pack = new PackWriter(this);
        foreach (var file in Walk(root, cancellationToken))
        {
            if (files.Count >= MaxFiles)
            {
                truncated = true;
                break;
            }

            var relative = Path.GetRelativePath(root, file.FullName);
            var length = file.Length;
            var ticks = file.LastWriteTimeUtc.Ticks;
            if (known is not null && known.TryGetValue(relative, out var old) && old.Size == length && old.WriteTicks == ticks
                && (old.Hash is not null || old.Binary || length > MaxFileSize))
            {
                files[relative] = old;
                continue;
            }

            string? hash = null;
            var binary = false;
            if (length <= MaxFileSize)
            {
                if (size >= MaxSize)
                {
                    full = true;
                }
                else
                {
                    (hash, binary, var added) = Keep(file.FullName, pack);
                    size += added;
                }
            }

            files[relative] = new SnapshotEntry(length, ticks, hash, binary);
        }

        if (pack.Commit())
        {
            SaveObjects();
        }

        var snapshot = new FolderSnapshot(root, files, truncated, full);
        SaveLast(snapshot);
        return snapshot;
    }

    /// <summary>The content kept under <paramref name="hash"/>, or null when it is gone (pruned).</summary>
    public byte[]? Read(string hash)
    {
        if (!Objects.TryGetValue(hash, out var at))
        {
            return null;
        }

        try
        {
            var compressed = ReadRaw(at);
            using var stream = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// Deletes content nothing needs any more: kept are the <paramref name="live"/> hashes (changes that can
    /// still be undone) and the last snapshot of every folder. Packs with nothing needed are deleted, packs
    /// partly needed are rewritten.
    /// </summary>
    public void Prune(IEnumerable<string> live)
    {
        var needed = new HashSet<string>(live, StringComparer.Ordinal);
        foreach (var snapshot in AllLast())
        {
            foreach (var entry in snapshot.Files.Values)
            {
                if (entry.Hash is { } hash)
                {
                    needed.Add(hash);
                }
            }
        }

        var objects = Objects;
        var changed = false;
        foreach (var group in objects.GroupBy(o => o.Value.Pack).ToList())
        {
            var keep = group.Where(o => needed.Contains(o.Key)).ToList();
            if (keep.Count == group.Count())
            {
                continue;
            }

            changed = true;
            try
            {
                if (keep.Count > 0)
                {
                    using var pack = new PackWriter(this);
                    foreach (var (hash, at) in keep)
                    {
                        pack.Add(ReadRaw(at), hash);
                    }

                    pack.Commit(); // points the kept objects to the new pack
                }

                foreach (var (hash, _) in group.Where(o => !needed.Contains(o.Key)))
                {
                    objects.Remove(hash);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The pack stays as it is; the next prune tries again.
            }
        }

        if (changed)
        {
            SaveObjects();
        }

        // Packs nothing points to: rewritten above, or left by a snapshot that failed half way.
        if (Directory.Exists(_packs))
        {
            var used = objects.Values.Select(o => o.Pack).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(_packs, "*.pack"))
            {
                if (!used.Contains(Path.GetFileName(file)))
                {
                    TryDelete(file);
                }
            }
        }
    }

    /// <summary>Binary content: a zero byte near the start (as git decides).</summary>
    public static bool IsBinary(ReadOnlySpan<byte> bytes) => bytes[..Math.Min(bytes.Length, 8000)].IndexOf((byte)0) >= 0;

    /// <summary>
    /// Stores a file's content: its hash (null when it cannot be read now — locked, gone — or is binary) and
    /// how many bytes the store grew by. The file is read in pieces of one shared buffer, hashed and
    /// compressed straight into the pack: no array of the whole file (large ones would stay in the large
    /// object heap and keep the IDE's memory up after the first snapshot).
    /// </summary>
    private (string? Hash, bool Binary, long Added) Keep(string path, PackWriter pack)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            var read = input.ReadAtLeast(buffer, Math.Min(8000, buffer.Length), throwOnEndOfStream: false);
            if (IsBinary(buffer.AsSpan(0, read)))
            {
                return (null, true, 0);
            }

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var start = pack.Begin();
            using (var zip = new GZipStream(pack.Stream, CompressionLevel.Fastest, leaveOpen: true))
            {
                while (read > 0)
                {
                    hasher.AppendData(buffer, 0, read);
                    zip.Write(buffer, 0, read);
                    read = input.Read(buffer, 0, buffer.Length);
                }
            }

            var hash = Convert.ToHexStringLower(hasher.GetHashAndReset());
            if (Objects.ContainsKey(hash) || pack.Has(hash))
            {
                pack.Undo(start); // the same content is kept already
                return (hash, false, 0);
            }

            return (hash, false, pack.End(start, hash).Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, false, 0); // read again next time (a half-written object is not referenced)
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private byte[] ReadRaw(ObjectRef at)
    {
        using var stream = new FileStream(Path.Combine(_packs, at.Pack), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = at.Offset;
        var buffer = new byte[at.Length];
        stream.ReadExactly(buffer);
        return buffer;
    }

    /// <summary>A new pack, created on the first object; its objects join the store on <see cref="Commit"/>.</summary>
    private sealed class PackWriter : IDisposable
    {
        private readonly SnapshotStore _store;
        private readonly Dictionary<string, ObjectRef> _added = new(StringComparer.Ordinal);
        private FileStream? _stream;
        private string? _name;

        public PackWriter(SnapshotStore store) => _store = store;

        public bool Has(string hash) => _added.ContainsKey(hash);

        /// <summary>The pack file, created on first use; objects are written at its end.</summary>
        public FileStream Stream
        {
            get
            {
                if (_stream is null)
                {
                    Directory.CreateDirectory(_store._packs);
                    _name = Guid.NewGuid().ToString("N") + ".pack";
                    _stream = new FileStream(Path.Combine(_store._packs, _name), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
                }

                return _stream;
            }
        }

        /// <summary>Where the next object starts.</summary>
        public long Begin() => Stream.Position;

        /// <summary>The object written since <paramref name="start"/> joins the store's objects on commit.</summary>
        public ObjectRef End(long start, string hash)
        {
            var at = new ObjectRef(_name!, start, checked((int)(Stream.Position - start)));
            _added[hash] = at;
            return at;
        }

        /// <summary>Drops what was written since <paramref name="start"/>.</summary>
        public void Undo(long start)
        {
            Stream.SetLength(start);
            Stream.Position = start;
        }

        /// <summary>Appends an object as it is (already compressed), when a pack is rewritten.</summary>
        public void Add(byte[] compressed, string hash)
        {
            var start = Begin();
            Stream.Write(compressed);
            End(start, hash);
        }

        /// <summary>Writes the pack out and adds its objects to the store; false when nothing was added.</summary>
        public bool Commit()
        {
            if (_stream is null)
            {
                return false;
            }

            _stream.Flush(flushToDisk: true);
            _stream.Dispose();
            _stream = null;
            foreach (var (hash, at) in _added)
            {
                _store.Objects[hash] = at;
            }

            return true;
        }

        public void Dispose()
        {
            // Not committed (a failure half way): the pack is not referenced, the next prune deletes it.
            _stream?.Dispose();
        }
    }

    private Dictionary<string, ObjectRef> LoadObjects()
    {
        try
        {
            if (File.Exists(_objectsFile))
            {
                using var stream = File.OpenRead(_objectsFile);
                if (JsonSerializer.Deserialize<Dictionary<string, ObjectRef>>(stream, Json) is { } loaded)
                {
                    // One string per pack name, not one per object.
                    var names = new Dictionary<string, string>(StringComparer.Ordinal);
                    var objects = new Dictionary<string, ObjectRef>(loaded.Count, StringComparer.Ordinal);
                    foreach (var (hash, at) in loaded)
                    {
                        if (!names.TryGetValue(at.Pack, out var name))
                        {
                            names[at.Pack] = name = at.Pack;
                        }

                        objects[hash] = at with { Pack = name };
                    }

                    return objects;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Lost: the packs are deleted by the next prune, snapshots start over.
        }

        return new Dictionary<string, ObjectRef>(StringComparer.Ordinal);
    }

    private void SaveObjects()
    {
        Directory.CreateDirectory(Folder);
        using (var stream = File.Create(_objectsFile + ".tmp"))
        {
            JsonSerializer.Serialize(stream, Objects, Json);
        }

        File.Move(_objectsFile + ".tmp", _objectsFile, overwrite: true);
    }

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

    private string IndexPath(string root) =>
        Path.Combine(_indexes, Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..32] + ".json");

    private sealed record IndexFile(string Root, IReadOnlyDictionary<string, SnapshotEntry> Files);

    private void SaveLast(FolderSnapshot snapshot)
    {
        try
        {
            Directory.CreateDirectory(_indexes);
            var path = IndexPath(snapshot.Root);
            using (var stream = File.Create(path + ".tmp"))
            {
                JsonSerializer.Serialize(stream, new IndexFile(snapshot.Root, snapshot.Files), Json);
            }

            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next turn reads the whole folder again: slower, not wrong.
        }
    }

    private FolderSnapshot? LoadLast(string root) => Load(IndexPath(root));

    private static FolderSnapshot? Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var stream = File.OpenRead(path);
            var index = JsonSerializer.Deserialize<IndexFile>(stream, Json);
            return index is null
                ? null
                : new FolderSnapshot(index.Root, new Dictionary<string, SnapshotEntry>(index.Files ?? new Dictionary<string, SnapshotEntry>(), StringComparer.OrdinalIgnoreCase), false, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The last snapshot of every folder, one at a time (each may hold tens of thousands of files).</summary>
    private IEnumerable<FolderSnapshot> AllLast() =>
        Directory.Exists(_indexes)
            ? Directory.EnumerateFiles(_indexes, "*.json").Select(Load).OfType<FolderSnapshot>()
            : [];

    /// <summary>The files of a folder, skipping the folders the tree skips and links (they may loop).</summary>
    private static IEnumerable<FileInfo> Walk(string root, CancellationToken cancellationToken)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            List<FileSystemInfo> entries;
            try
            {
                entries = directory.EnumerateFileSystemInfos().ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo sub)
                {
                    if (!DirectoryReader.IgnoredDirectories.Contains(sub.Name) && !sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        pending.Push(sub);
                    }
                }
                else if (entry is FileInfo file && !DirectoryReader.IgnoredFiles.Contains(file.Name))
                {
                    yield return file;
                }
            }
        }
    }
}
