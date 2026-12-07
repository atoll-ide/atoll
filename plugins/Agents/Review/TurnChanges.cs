using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AgentsPlugin.Acp;
using Atoll.Core.Editing;
using Atoll.Core.Localization;

namespace AgentsPlugin.Review;

public enum ChangeKind
{
    Added,
    Modified,
    Deleted,
}

/// <summary>What became of a change after the turn.</summary>
public enum ChangeState
{
    /// <summary>Not decided yet: the change stays unless undone.</summary>
    Open,
    Kept,
    Reverted,
}

public enum RevertResult
{
    Done,

    /// <summary>The file changed again after the turn (the user, or a later turn): undoing would lose that.</summary>
    ChangedSince,

    /// <summary>The old content was not kept (too big, binary, store full or pruned).</summary>
    NotKept,

    Failed,
}

/// <summary>One file the turn added, changed or deleted, with its lines added and removed when known.</summary>
public sealed class FileChange
{
    internal FileChange(string path, ChangeKind kind, SnapshotEntry? before, SnapshotEntry? after)
    {
        Path = path;
        Kind = kind;
        Before = before;
        After = after;
    }

    /// <summary>Relative to the folder.</summary>
    public string Path { get; }

    public ChangeKind Kind { get; }

    public SnapshotEntry? Before { get; }

    public SnapshotEntry? After { get; }

    public int? LinesAdded { get; internal set; }

    public int? LinesRemoved { get; internal set; }

    public ChangeState State { get; internal set; }

    /// <summary>Undo is possible: a new file can always be deleted, others need their old content.</summary>
    public bool CanRevert => Kind == ChangeKind.Added || Before?.Hash is not null;
}

/// <summary>
/// The files an agent's turn changed in the folder, found by comparing the snapshots before and after it,
/// and the way back: show the diff, keep, or undo per file or all at once. Shown as an entry of the chat.
/// </summary>
public sealed class TurnChanges : TranscriptItem
{
    private readonly SnapshotStore _store;

    private TurnChanges(SnapshotStore store, string root, List<FileChange> files)
    {
        _store = store;
        Root = root;
        Files = files;
    }

    public string Root { get; }

    /// <summary>The content this entry needs from the store (to show and undo it).</summary>
    public IEnumerable<string> Hashes => Files.SelectMany(f => new[] { f.Before?.Hash, f.After?.Hash }).OfType<string>();

    public IReadOnlyList<FileChange> Files { get; }

    public int LinesAdded => Files.Sum(f => f.LinesAdded ?? 0);

    public int LinesRemoved => Files.Sum(f => f.LinesRemoved ?? 0);

    /// <summary>
    /// What changed between two snapshots of one folder, sorted by path, with line counts (reads the store:
    /// call off the UI thread). Null when nothing changed.
    /// </summary>
    public static TurnChanges? Compare(SnapshotStore store, FolderSnapshot before, FolderSnapshot after)
    {
        var files = new List<FileChange>();
        foreach (var (path, now) in after.Files)
        {
            if (!before.Files.TryGetValue(path, out var was))
            {
                files.Add(new FileChange(path, ChangeKind.Added, null, now));
            }
            else if (Differs(was, now))
            {
                files.Add(new FileChange(path, ChangeKind.Modified, was, now));
            }
        }

        // A folder cut at the file limit does not say what is past it: not "deleted".
        if (!after.Truncated)
        {
            foreach (var (path, was) in before.Files)
            {
                if (!after.Files.ContainsKey(path))
                {
                    files.Add(new FileChange(path, ChangeKind.Deleted, was, null));
                }
            }
        }

        if (files.Count == 0)
        {
            return null;
        }

        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
        var changes = new TurnChanges(store, after.Root, files);
        foreach (var file in files)
        {
            changes.CountLines(file);
        }

        return changes;
    }

    /// <summary>Same content: by hash when both are kept (a file rewritten as it was is no change), else by size and time.</summary>
    private static bool Differs(SnapshotEntry was, SnapshotEntry now) =>
        was.Hash is not null && now.Hash is not null
            ? was.Hash != now.Hash
            : was.Size != now.Size || was.WriteTicks != now.WriteTicks;

    /// <summary>The text before and after (empty for a missing side), or null when a side was not kept.</summary>
    public (string Old, string New)? Texts(FileChange file)
    {
        var old = Text(file.Before);
        var now = Text(file.After);
        return old is null || now is null ? null : (old, now);
    }

    /// <summary>
    /// The first line the turn changed in the file now (0-based), to open the file there; 0 when unknown
    /// (the text was not kept, too many changes) or the file is new.
    /// </summary>
    public int FirstChangedLine(FileChange file)
    {
        if (Texts(file) is not var (old, now))
        {
            return 0;
        }

        var lines = LineDiff.Compare(LineDiff.SplitLines(old), LineDiff.SplitLines(now));
        if (lines is null)
        {
            return 0;
        }

        // The new-text line of the first change: an added line has its number, a removed one sits before the next line.
        var newLine = 0;
        foreach (var line in lines)
        {
            if (line.Kind != LineDiff.Kind.Same)
            {
                return line.Kind == LineDiff.Kind.Added ? line.NewNumber - 1 : newLine;
            }

            newLine = line.NewNumber;
        }

        return 0;
    }

    /// <summary>A unified diff of the file, or a line saying why there is none.</summary>
    public string Diff(FileChange file)
    {
        if (Texts(file) is not var (old, now))
        {
            return L.T("agents.changes.noSnapshot", "The file's content was not saved in the snapshot (a large or binary file) — the difference cannot be shown.");
        }

        var name = file.Path.Replace('\\', '/');
        var lines = LineDiff.Compare(LineDiff.SplitLines(old), LineDiff.SplitLines(now));
        return lines is null
            ? L.T("agents.changes.tooMany", "Too many changes to show the difference.")
            : LineDiff.Unified(lines, file.Kind == ChangeKind.Added ? "/dev/null" : "a/" + name, file.Kind == ChangeKind.Deleted ? "/dev/null" : "b/" + name);
    }

    /// <summary>
    /// Undoes one change: puts the old content back, deletes a file the turn created, brings back one it
    /// deleted. Unless <paramref name="force"/>d, refuses when the file is no longer as the turn left it.
    /// </summary>
    public RevertResult Revert(FileChange file, bool force = false)
    {
        if (file.State == ChangeState.Reverted)
        {
            return RevertResult.Done;
        }

        if (!file.CanRevert)
        {
            return RevertResult.NotKept;
        }

        var full = Path.Combine(Root, file.Path);
        try
        {
            if (!force && !IsAsLeft(full, file.After))
            {
                return RevertResult.ChangedSince;
            }

            if (file.Kind == ChangeKind.Added)
            {
                if (File.Exists(full))
                {
                    File.Delete(full);
                }
            }
            else
            {
                var bytes = _store.Read(file.Before!.Hash!);
                if (bytes is null)
                {
                    return RevertResult.NotKept;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                var temp = full + ".atoll-revert";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, full, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return RevertResult.Failed;
        }

        file.State = ChangeState.Reverted;
        return RevertResult.Done;
    }

    /// <summary>The file is as the turn left it (or still missing, if the turn deleted it).</summary>
    private bool IsAsLeft(string full, SnapshotEntry? after)
    {
        var info = new FileInfo(full);
        if (after is null)
        {
            return !info.Exists;
        }

        if (!info.Exists || info.Length != after.Size)
        {
            return false;
        }

        if (info.LastWriteTimeUtc.Ticks == after.WriteTicks)
        {
            return true;
        }

        // Touched but maybe the same text (an editor saved it unchanged).
        return after.Hash is not null && Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(full))) == after.Hash;
    }

    private string? Text(SnapshotEntry? entry)
    {
        if (entry is null)
        {
            return "";
        }

        if (entry.Hash is null || _store.Read(entry.Hash) is not { } bytes)
        {
            return null;
        }

        return Decode(bytes);
    }

    /// <summary>UTF-8 (with or without BOM) or UTF-16 by BOM: the diff is for reading, not for writing back.</summary>
    internal static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }

    private void CountLines(FileChange file)
    {
        if (Texts(file) is not var (old, now))
        {
            return;
        }

        var oldLines = LineDiff.SplitLines(old);
        var newLines = LineDiff.SplitLines(now);
        if (oldLines.Length == 0 || newLines.Length == 0)
        {
            file.LinesAdded = newLines.Length; // a new or deleted file: no comparison needed
            file.LinesRemoved = oldLines.Length;
            return;
        }

        var lines = LineDiff.Compare(oldLines, newLines);
        if (lines is null)
        {
            return;
        }

        file.LinesAdded = lines.Count(l => l.Kind == LineDiff.Kind.Added);
        file.LinesRemoved = lines.Count(l => l.Kind == LineDiff.Kind.Removed);
    }
}
