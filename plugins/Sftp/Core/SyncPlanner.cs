using System;
using System.Collections.Generic;
using System.Linq;
using Atoll.Core.Files;
using Atoll.Core.Localization;

namespace SftpPlugin.Core;

public enum SyncDirection
{
    /// <summary>Changes go both ways.</summary>
    Both,

    /// <summary>Only local changes go to the server; server changes wait.</summary>
    Upload,

    /// <summary>Only server changes come here; local changes wait.</summary>
    Download,
}

public enum SyncActionKind
{
    Upload,
    Download,
    DeleteRemote,
    DeleteLocal,

    /// <summary>Same size on both sides but no proof they are equal: download and compare hashes.</summary>
    Verify,

    /// <summary>Gone on both sides: only the base entry is dropped.</summary>
    Forget,

    /// <summary>Needs the user's choice; nothing happens until it is resolved.</summary>
    Conflict,
}

public enum ConflictKind
{
    None,

    /// <summary>Changed here and on the server since the last sync.</summary>
    BothChanged,

    /// <summary>Not synced before, exists on both sides and differs.</summary>
    BothNew,

    LocalChangedRemoteDeleted,
    LocalDeletedRemoteChanged,
}

public enum ConflictChoice
{
    KeepLocal,
    KeepRemote,
}

/// <summary>One step of a sync. <see cref="Local"/>/<see cref="Remote"/> are the states the plan was made from.</summary>
public sealed record SyncAction(SyncActionKind Kind, string Path, FileState? Local, FileState? Remote, ConflictKind Conflict = ConflictKind.None)
{
    public bool IsDelete => Kind is SyncActionKind.DeleteLocal or SyncActionKind.DeleteRemote;

    /// <summary>What resolving a conflict does: keep one side's version, which may be "no file".</summary>
    public SyncAction Resolve(ConflictChoice choice)
    {
        if (Kind != SyncActionKind.Conflict)
        {
            throw new InvalidOperationException(L.T("sftp.notAConflict", "this is not a conflict"));
        }

        var kind = choice == ConflictChoice.KeepLocal
            ? (Local is null ? SyncActionKind.DeleteRemote : SyncActionKind.Upload)
            : (Remote is null ? SyncActionKind.DeleteLocal : SyncActionKind.Download);
        return this with { Kind = kind, Conflict = ConflictKind.None };
    }
}

/// <summary>What a sync would do, made before anything is touched: shown to the user as the preview.</summary>
public sealed class SyncPlan
{
    public SyncPlan(IReadOnlyList<SyncAction> actions, IReadOnlyList<(string Path, DateTimeOffset Modified)> touched, IReadOnlyList<string> unsafeRemote)
    {
        Actions = actions;
        TouchedLocal = touched;
        UnsafeRemotePaths = unsafeRemote;
    }

    /// <summary>Sorted by path.</summary>
    public IReadOnlyList<SyncAction> Actions { get; }

    /// <summary>Local files with a new time but the same content: only the base needs the new time.</summary>
    public IReadOnlyList<(string Path, DateTimeOffset Modified)> TouchedLocal { get; }

    /// <summary>
    /// Server names that cannot be a local file safely ("..", "a:b", "x\y", or "A.txt" next to "a.txt", one file in
    /// Windows): skipped, shown as a warning.
    /// </summary>
    public IReadOnlyList<string> UnsafeRemotePaths { get; }

    /// <summary>Synced files left alone, because their local folder is a link now or could not be read.</summary>
    public IReadOnlyList<string> NotSeen { get; init; } = [];

    public IEnumerable<SyncAction> Of(SyncActionKind kind) => Actions.Where(a => a.Kind == kind);

    public bool IsEmpty => Actions.Count == 0;

    public void ApplyTouches(SyncBase syncBase)
    {
        foreach (var (path, modified) in TouchedLocal)
        {
            syncBase.TouchLocal(path, modified);
        }
    }
}

/// <summary>
/// Three-way comparison: the base (both sides after the last sync), the local files and the server files.
/// Each side is compared only with its own state in the base, so clock skew between client and server
/// does not matter. Files excluded by the rules are left alone, even if the base still knows them.
/// </summary>
public static class SyncPlanner
{
    /// <summary>Times on the local disk closer than this are the same (FAT keeps 2 s).</summary>
    public static readonly TimeSpan LocalTimePrecision = TimeSpan.FromSeconds(2);

    /// <param name="hashOf">SHA-256 of a local file by relative path; called only when a time changed but the size did not.</param>
    /// <param name="notSeen">Local folders and links whose contents are unknown (<see cref="LocalFiles.Scan"/>).</param>
    public static SyncPlan Plan(
        IReadOnlyDictionary<string, BaseEntry> syncBase,
        IReadOnlyDictionary<string, FileState> local,
        IReadOnlyDictionary<string, FileState> remote,
        SyncDirection direction,
        IgnoreRules rules,
        TimeSpan remoteTimePrecision,
        Func<string, string?> hashOf,
        IReadOnlyCollection<string>? notSeen = null)
    {
        var actions = new List<SyncAction>();
        var touched = new List<(string, DateTimeOffset)>();
        var clashes = CaseClashes(remote.Keys);
        var unsafeRemote = remote.Keys.Where(p => !SyncPaths.IsSafe(p) || clashes.Contains(p)).OrderBy(p => p, StringComparer.Ordinal).ToList();
        var unknown = new HashSet<string>(notSeen ?? [], StringComparer.OrdinalIgnoreCase);
        var leftAlone = new List<string>();

        var paths = new SortedSet<string>(StringComparer.Ordinal);
        paths.UnionWith(local.Keys);
        paths.UnionWith(remote.Keys.Where(SyncPaths.IsSafe));
        paths.UnionWith(syncBase.Keys.Where(SyncPaths.IsSafe));

        foreach (var path in paths)
        {
            if (rules.IsIgnored(path, isDirectory: false))
            {
                continue;
            }

            if (clashes.Contains(path))
            {
                continue;
            }

            if (unknown.Count > 0 && IsUnder(path, unknown))
            {
                if (syncBase.ContainsKey(path))
                {
                    leftAlone.Add(path);
                }

                continue;
            }

            FileState? l = local.TryGetValue(path, out var ls) ? ls : null;
            FileState? r = remote.TryGetValue(path, out var rs) ? rs : null;
            var b = syncBase.TryGetValue(path, out var entry) ? entry : null;

            if (Decide(path, b, l, r, remoteTimePrecision, hashOf, touched) is { } kind)
            {
                var (actionKind, conflict) = kind;
                if (Allowed(actionKind, direction))
                {
                    actions.Add(new SyncAction(actionKind, path, l, r, conflict));
                }
            }
        }

        return new SyncPlan(actions, touched, unsafeRemote) { NotSeen = leftAlone };
    }

    /// <summary>The path itself or one of its folders is in <paramref name="folders"/>.</summary>
    private static bool IsUnder(string path, HashSet<string> folders)
    {
        for (var end = path.Length; end > 0; end = path.LastIndexOf('/', end - 1))
        {
            if (folders.Contains(path[..end]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Server files that Windows cannot tell apart, because they or their folders differ only in case. Synced, one
    /// would overwrite the other, and the next sync would take the other for deleted. In any case: the set ignores it.
    /// </summary>
    private static HashSet<string> CaseClashes(IEnumerable<string> remote)
    {
        var all = remote as ICollection<string> ?? remote.ToList();
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var clashing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in all)
        {
            for (var end = path.Length; end > 0; end = path.LastIndexOf('/', end - 1))
            {
                var part = path[..end];
                if (!seen.TryAdd(part, part))
                {
                    if (seen[part] == part)
                    {
                        break; // its folders were looked at with the first file in it
                    }

                    clashing.Add(part);
                }
            }
        }

        return clashing.Count == 0
            ? clashing
            : new HashSet<string>(all.Where(p => IsUnder(p, clashing)), StringComparer.OrdinalIgnoreCase);
    }

    private static (SyncActionKind, ConflictKind)? Decide(
        string path, BaseEntry? b, FileState? l, FileState? r, TimeSpan remotePrecision,
        Func<string, string?> hashOf, List<(string, DateTimeOffset)> touched)
    {
        if (b is null)
        {
            return (l, r) switch
            {
                (null, null) => null,
                (not null, null) => (SyncActionKind.Upload, ConflictKind.None),
                (null, not null) => (SyncActionKind.Download, ConflictKind.None),
                _ => l.Value.Size == r!.Value.Size
                    ? (SyncActionKind.Verify, ConflictKind.BothNew)
                    : (SyncActionKind.Conflict, ConflictKind.BothNew),
            };
        }

        var localChanged = l is { } lv && LocalChanged(path, b, lv, hashOf, touched);
        var remoteChanged = r is { } rv && (rv.Size != b.RemoteSize || !Close(rv.Modified, b.RemoteModified, remotePrecision));

        return (l, r) switch
        {
            (null, null) => (SyncActionKind.Forget, ConflictKind.None),
            (not null, null) => localChanged
                ? (SyncActionKind.Conflict, ConflictKind.LocalChangedRemoteDeleted)
                : (SyncActionKind.DeleteLocal, ConflictKind.None),
            (null, not null) => remoteChanged
                ? (SyncActionKind.Conflict, ConflictKind.LocalDeletedRemoteChanged)
                : (SyncActionKind.DeleteRemote, ConflictKind.None),
            _ => (localChanged, remoteChanged) switch
            {
                (false, false) => null,
                (true, false) => (SyncActionKind.Upload, ConflictKind.None),
                (false, true) => (SyncActionKind.Download, ConflictKind.None),
                _ => l.Value.Size == r!.Value.Size
                    ? (SyncActionKind.Verify, ConflictKind.BothChanged)
                    : (SyncActionKind.Conflict, ConflictKind.BothChanged),
            },
        };
    }

    private static bool LocalChanged(string path, BaseEntry b, FileState now, Func<string, string?> hashOf, List<(string, DateTimeOffset)> touched)
    {
        if (now.Size != b.LocalSize)
        {
            return true;
        }

        if (Close(now.Modified, b.LocalModified, LocalTimePrecision))
        {
            return false;
        }

        // Same size, new time: saved without changes, checked out by git, copied... Only the content tells.
        string? hash;
        try
        {
            hash = hashOf(path);
        }
        catch (Exception)
        {
            return true;
        }

        if (hash is not null && string.Equals(hash, b.LocalHash, StringComparison.OrdinalIgnoreCase))
        {
            touched.Add((path, now.Modified));
            return false;
        }

        return true;
    }

    private static bool Close(DateTimeOffset a, DateTimeOffset b, TimeSpan precision) =>
        (a - b).Duration() <= precision;

    private static bool Allowed(SyncActionKind kind, SyncDirection direction) => direction switch
    {
        SyncDirection.Upload => kind is not (SyncActionKind.Download or SyncActionKind.DeleteLocal),
        SyncDirection.Download => kind is not (SyncActionKind.Upload or SyncActionKind.DeleteRemote),
        _ => true,
    };
}
