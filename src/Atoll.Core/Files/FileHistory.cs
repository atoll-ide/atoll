using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Search;
using Atoll.Core.Settings;

namespace Atoll.Core.Files;

/// <summary>How a version of a file came to be.</summary>
public enum VersionKind
{
    /// <summary>As the file was when the IDE first saw it.</summary>
    Opened,
    Saved,
    AutoSaved,

    /// <summary>Replace in the whole project.</summary>
    Replaced,

    /// <summary>Written by someone else: an agent, a script, git, another editor.</summary>
    External,

    /// <summary>An earlier version was brought back.</summary>
    Restored,

    /// <summary>Edits that never reached the disk: thrown away when the tab was closed or another text was loaded.</summary>
    Unsaved,
}

/// <param name="Hash">Of the bytes, which are kept exactly as on disk: encoding, BOM and line endings come back too.</param>
public sealed record FileVersion(DateTime TimeUtc, VersionKind Kind, string Hash, long Size);

/// <summary>A file the history knows and that is no longer on the disk.</summary>
public sealed record DeletedFile(string Path, FileVersion Last);

/// <summary>
/// Earlier versions of the files opened in the IDE, to bring one back without Git. Kept in the data folder, never in
/// the project: <c>files\&lt;key&gt;.json</c> lists the versions of one file, <c>objects\</c> holds the contents, gzipped,
/// each once. Recording runs in the background, one after another, and never fails loudly: without a history the
/// file is still saved. Thread-safe.
/// </summary>
public sealed class FileHistory
{
    public const long MaxFileSize = 5 << 20;

    /// <summary>Auto save writes every second or so while typing: such versions become one.</summary>
    public static readonly TimeSpan JoinAutoSaves = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The same for saves by hand and for programs that write a file many times. Short on purpose: a good version
    /// saved shortly before a bad one must stay.
    /// </summary>
    public static readonly TimeSpan JoinOthers = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Generated or not the user's: opened to look at, never edited.</summary>
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { ".git", "node_modules", "__pycache__", ".venv" };

    /// <summary>Keys and passwords: the history must not become one more place they leak from.</summary>
    private static readonly HashSet<string> SecretExtensions = new(StringComparer.OrdinalIgnoreCase) { ".pem", ".key", ".pfx", ".p12", ".ppk", ".jks", ".keystore", ".kdbx" };

    private readonly string _files;
    private readonly string _objects;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly string _stampFile;
    private string _stamp = "";
    private bool _touched;
    private readonly object _queueGate = new();
    private Task _queue = Task.CompletedTask;
    private Dictionary<string, Record>? _records;
    private readonly Dictionary<string, int> _references = new(StringComparer.Ordinal);

    public FileHistory(string folder, TimeProvider? time = null)
    {
        Folder = Path.GetFullPath(folder);
        _files = Path.Combine(Folder, "files");
        _objects = Path.Combine(Folder, "objects");
        _stampFile = Path.Combine(Folder, "changed");
        _time = time ?? TimeProvider.System;
    }

    public string Folder { get; }

    /// <summary>Off: nothing new is recorded; what is there stays until <see cref="Clear"/>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>A file got a new version, or the history was cleared (null). On a background thread.</summary>
    public event Action<string?>? Changed;

    /// <summary>All versions of a file, the oldest first.</summary>
    private sealed class Record
    {
        public string Path { get; set; } = "";

        public List<FileVersion> Versions { get; set; } = new();

        /// <summary>What the disk had last, as far as the IDE knows.</summary>
        [JsonIgnore]
        public FileVersion? OnDisk => Versions.LastOrDefault(v => v.Kind != VersionKind.Unsaved);
    }

    /// <summary>Whether versions of this file are kept at all.</summary>
    public bool Accepts(string path)
    {
        var name = Path.GetFileName(path);
        if (SecretExtensions.Contains(Path.GetExtension(name)) || name.StartsWith("id_", StringComparison.OrdinalIgnoreCase) && !name.Contains('.')
            || IsEnvironmentFile(name))
        {
            return false;
        }

        var full = Path.GetFullPath(path);
        return !full.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
               && !full.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).SkipLast(1).Any(SkippedFolders.Contains);
    }

    /// <summary>".env", ".env.local", but not ".env.example": that one is written to be shared.</summary>
    private static bool IsEnvironmentFile(string name) =>
        (name.Equals(".env", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
        && !name.EndsWith(".example", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".sample", StringComparison.OrdinalIgnoreCase)
        && !name.EndsWith(".template", StringComparison.OrdinalIgnoreCase);

    // ---------- Recording ----------

    /// <summary>Keeps a version, in the background.</summary>
    /// <param name="content">The file's bytes; called on the background thread.</param>
    /// <param name="writtenUtc">When the file got this content, if that was earlier than now.</param>
    public void Add(string path, VersionKind kind, Func<byte[]> content, DateTime? writtenUtc = null)
    {
        if (!Enabled || !Accepts(path))
        {
            return;
        }

        Enqueue(() => AddNow(Path.GetFullPath(path), kind, content(), writtenUtc));
    }

    /// <summary>Waits until everything recorded so far is on the disk (closing the IDE, tests).</summary>
    /// <returns>false when it took longer.</returns>
    public bool Flush(TimeSpan timeout)
    {
        Task queue;
        lock (_queueGate)
        {
            queue = _queue;
        }

        return queue.Wait(timeout);
    }

    private void Enqueue(Action work)
    {
        lock (_queueGate)
        {
            _queue = _queue.ContinueWith(_ =>
            {
                try
                {
                    work();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException or EncoderFallbackException)
                {
                    // A full disk, a file in use: this version is missing, the next one is tried again.
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    private void AddNow(string path, VersionKind kind, byte[] content, DateTime? writtenUtc)
    {
        if (content.Length > MaxFileSize || TextSearch.LooksBinary(content))
        {
            return;
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        lock (_gate)
        {
            using var turn = TakeTurn();
            var records = Records();
            if (!records.TryGetValue(path, out var record))
            {
                record = Renamed(path, hash, content.Length) ?? new Record { Path = path };
                records[path] = record;
            }

            var last = record.Versions.LastOrDefault();
            if (last?.Hash == hash || (kind == VersionKind.Opened && record.OnDisk?.Hash == hash))
            {
                if (kind != VersionKind.Unsaved && last is { Kind: VersionKind.Unsaved } && last.Hash == hash)
                {
                    record.Versions[^1] = last with { Kind = kind }; // the edits were saved after all
                    Write(record);
                }

                return; // nothing new
            }

            var now = _time.GetUtcNow().UtcDateTime;
            var time = writtenUtc is { } written && written < now && (last is null || written > last.TimeUtc) ? written : now;
            Store(hash, content);
            var version = new FileVersion(time, kind, hash, content.Length);
            if (last is not null && Joins(last, version, record.Versions))
            {
                record.Versions[^1] = version;
                AddReference(hash);
                Write(record);
                Release(last.Hash);
            }
            else
            {
                record.Versions.Add(version);
                AddReference(hash);
                Write(record);
            }
        }

        Changed?.Invoke(path);
    }

    /// <summary>
    /// Whether the new version takes the place of the last one: the same kind, soon after. Counted from the version
    /// before both, so a long row of quick saves still leaves one every so often.
    /// </summary>
    private static bool Joins(FileVersion last, FileVersion version, List<FileVersion> versions)
    {
        if (last.Kind != version.Kind || version.Kind is VersionKind.Opened or VersionKind.Unsaved or VersionKind.Restored || versions.Count < 2)
        {
            return false;
        }

        var window = version.Kind == VersionKind.AutoSaved ? JoinAutoSaves : JoinOthers;
        return version.TimeUtc - last.TimeUtc < window && version.TimeUtc - versions[^2].TimeUtc < 2 * window;
    }

    /// <summary>
    /// A file seen for the first time with exactly the text of one that is gone: it was renamed or moved, and its
    /// history goes on under the new name.
    /// </summary>
    private Record? Renamed(string path, string hash, long size)
    {
        if (size == 0)
        {
            return null;
        }

        var old = Records().Values.FirstOrDefault(r => r.OnDisk?.Hash == hash && !File.Exists(r.Path));
        if (old is null)
        {
            return null;
        }

        Records().Remove(old.Path);
        var oldFile = FileOf(old.Path);
        old.Path = path;
        Write(old);
        File.Delete(oldFile);
        return old;
    }

    // ---------- Reading ----------

    /// <summary>The versions of a file, the newest first.</summary>
    public IReadOnlyList<FileVersion> Versions(string path)
    {
        lock (_gate)
        {
            ForgetIfChanged();
            return Records().TryGetValue(Path.GetFullPath(path), out var record) ? Enumerable.Reverse(record.Versions).ToList() : [];
        }
    }

    /// <summary>The bytes of a version; null when they are damaged or gone.</summary>
    public byte[]? Read(FileVersion version)
    {
        try
        {
            using var file = File.OpenRead(ObjectFile(version.Hash));
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var content = new MemoryStream();
            gzip.CopyTo(content);
            var bytes = content.ToArray();
            return Convert.ToHexStringLower(SHA256.HashData(bytes)) == version.Hash ? bytes : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Files under a folder that the history knows and that are gone from the disk, the last changed first.</summary>
    public IReadOnlyList<DeletedFile> Deleted(string root)
    {
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        if (!Directory.Exists(root))
        {
            return []; // a drive that is not plugged in: its files are not deleted
        }

        List<Record> records;
        lock (_gate)
        {
            ForgetIfChanged();
            records = Records().Values.Where(r => r.Path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return records
            .Where(r => r.OnDisk is { Size: > 0 } && !File.Exists(r.Path))
            .Select(r => new DeletedFile(r.Path, r.OnDisk!))
            .OrderByDescending(d => d.Last.TimeUtc)
            .ToList();
    }

    // ---------- Room ----------

    /// <summary>What the history takes on the disk.</summary>
    /// <remarks>Without the stamp of several windows.</remarks>
    public long SizeOnDisk()
    {
        try
        {
            return Directory.Exists(Folder) ? new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.FullName != _stampFile).Sum(f => f.Length) : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Drops what is too old, in the background, then the oldest while the contents take more than
    /// <paramref name="maxBytes"/>. The age of a version counts from when the next one replaced it: a text from a
    /// year ago that was changed yesterday is worth keeping.
    /// </summary>
    public void Prune(TimeSpan keep, long maxBytes) => Enqueue(() =>
    {
        lock (_gate)
        {
            using var turn = TakeTurn();
            var records = Records();
            var limit = _time.GetUtcNow().UtcDateTime - keep;
            foreach (var record in records.Values.ToList())
            {
                var expired = record.Versions.Where((_, i) => ReplacedAt(record, i) < limit).ToList();
                Drop(record, expired);
            }

            var sizes = _references.Keys.ToDictionary(h => h, h => LengthOf(ObjectFile(h)));
            var total = sizes.Values.Sum();
            foreach (var (record, version, _) in records.Values
                         .SelectMany(r => r.Versions.Select((v, i) => (Record: r, Version: v, Until: ReplacedAt(r, i))))
                         .OrderBy(x => x.Until).ToList())
            {
                if (total <= maxBytes)
                {
                    break;
                }

                Drop(record, [version]);
                if (!_references.ContainsKey(version.Hash))
                {
                    total -= sizes[version.Hash];
                }
            }

            DeleteStrayObjects();
        }
    });

    private static DateTime ReplacedAt(Record record, int index) =>
        index + 1 < record.Versions.Count ? record.Versions[index + 1].TimeUtc : record.Versions[index].TimeUtc;

    private void Drop(Record record, List<FileVersion> versions)
    {
        if (versions.Count == 0)
        {
            return;
        }

        foreach (var version in versions)
        {
            record.Versions.Remove(version);
        }

        if (record.Versions.Count == 0)
        {
            Records().Remove(record.Path);
            Touch();
            File.Delete(FileOf(record.Path));
        }
        else
        {
            Write(record);
        }

        foreach (var version in versions)
        {
            Release(version.Hash); // after the list: a crash in between leaves a stray content, not a missing one
        }
    }

    /// <summary>Forgets everything.</summary>
    public void Clear()
    {
        Enqueue(() =>
        {
            lock (_gate)
            {
                using var turn = TakeTurn();
                Touch();
                foreach (var folder in new[] { _files, _objects })
                {
                    if (Directory.Exists(folder))
                    {
                        Directory.Delete(folder, recursive: true);
                    }
                }

                _records = null;
                _references.Clear();
            }

            Changed?.Invoke(null);
        });
    }

    // ---------- Several windows ----------

    /// <summary>
    /// The history belongs to all windows of the IDE. Whoever changes it takes the turn and leaves a new stamp; a
    /// window that finds a stamp it does not know reads the lists again. Without that a window would drop the versions
    /// another one has added, or delete a text only the other one's list names.
    /// </summary>
    private Turn TakeTurn()
    {
        var turn = SharedLock.Take(Folder, TimeSpan.FromSeconds(10)) ?? throw new IOException("Another window is writing the history");
        ForgetIfChanged();
        return new Turn(this, turn);
    }

    private readonly struct Turn(FileHistory history, SharedLock turn) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                if (history._touched)
                {
                    history._touched = false;
                    history.WriteStamp(); // again: who read in between has half of it
                }
            }
            finally
            {
                turn.Dispose();
            }
        }
    }

    private void ForgetIfChanged()
    {
        if (_records is not null && ReadStamp() != _stamp)
        {
            _records = null;
        }
    }

    private void Touch()
    {
        if (!_touched)
        {
            _touched = true;
            WriteStamp();
        }
    }

    private void WriteStamp()
    {
        Directory.CreateDirectory(Folder);
        var stamp = Guid.NewGuid().ToString("N");
        using (var stream = new FileStream(_stampFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            stream.Write(Encoding.ASCII.GetBytes(stamp));
        }

        _stamp = stamp;
    }

    private string ReadStamp()
    {
        try
        {
            using var stream = new FileStream(_stampFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.ASCII);
            return reader.ReadToEnd();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "?"; // not known: the lists are read again
        }
    }

    // ---------- Disk ----------

    private Dictionary<string, Record> Records()
    {
        if (_records is not null)
        {
            return _records;
        }

        _stamp = ReadStamp(); // before the lists: what changes while they are read is seen next time
        var records = new Dictionary<string, Record>(StringComparer.OrdinalIgnoreCase);
        _references.Clear();
        foreach (var file in Directory.Exists(_files) ? Directory.EnumerateFiles(_files, "*.json") : [])
        {
            try
            {
                if (JsonSerializer.Deserialize<Record>(File.ReadAllText(file), Json) is { Path.Length: > 0, Versions.Count: > 0 } record
                    && record.Versions.All(v => v is { Hash.Length: 64 } && v.Hash.All(char.IsAsciiHexDigitLower)))
                {
                    records[record.Path] = record;
                    record.Versions.ForEach(v => AddReference(v.Hash));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                // One damaged list does not take the others with it.
            }
        }

        return _records = records;
    }

    private string FileOf(string path) =>
        Path.Combine(_files, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..32] + ".json");

    private string ObjectFile(string hash) => Path.Combine(_objects, hash[..2], hash + ".gz");

    private void Write(Record record)
    {
        Touch();
        WriteWhole(FileOf(record.Path), stream => JsonSerializer.Serialize(stream, record, Json));
    }

    private void Store(string hash, byte[] content)
    {
        if (_references.ContainsKey(hash) && File.Exists(ObjectFile(hash)))
        {
            return;
        }

        WriteWhole(ObjectFile(hash), stream =>
        {
            using var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true);
            gzip.Write(content);
        });
    }

    /// <summary>Through a temporary file that reaches the disk first: a crash leaves the old file or the new one.</summary>
    private static void WriteWhole(string file, Action<Stream> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            write(stream);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, file, overwrite: true);
    }

    private void AddReference(string hash) => _references[hash] = _references.GetValueOrDefault(hash) + 1;

    private void Release(string hash)
    {
        if (_references.GetValueOrDefault(hash) > 1)
        {
            _references[hash]--;
            return;
        }

        Touch();
        _references.Remove(hash);
        File.Delete(ObjectFile(hash));
    }

    /// <summary>Contents no list names: left by a crash between writing the two.</summary>
    private void DeleteStrayObjects()
    {
        foreach (var file in Directory.Exists(_objects) ? Directory.EnumerateFiles(_objects, "*", SearchOption.AllDirectories).ToList() : [])
        {
            if (!file.EndsWith(".gz", StringComparison.Ordinal) || !_references.ContainsKey(Path.GetFileNameWithoutExtension(file)))
            {
                File.Delete(file);
            }
        }
    }

    private static long LengthOf(string file) => new FileInfo(file) is { Exists: true } info ? info.Length : 0;
}
