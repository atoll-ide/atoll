using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Files;
using Atoll.Core.Localization;

namespace SftpPlugin.Core;

/// <summary>What happened to files uploaded on save.</summary>
public sealed class SaveUploadResult
{
    public List<string> Uploaded { get; } = new();

    /// <summary>Not changed against the server (same content): nothing was sent.</summary>
    public List<string> Same { get; } = new();

    /// <summary>Changed on the server too, or deleted there: not sent.</summary>
    public List<SyncAction> Conflicts { get; } = new();

    public List<SyncFailure> Failed { get; } = new();

    public bool Cancelled { get; set; }
}

/// <summary>A plan ready to be shown: what was compared and how long it took.</summary>
public sealed class SyncPreview
{
    public required SyncProfile Profile { get; init; }
    public required SyncPlan Plan { get; init; }
    public required SyncDirection Direction { get; init; }
    public required int LocalFiles { get; init; }
    public required int RemoteFiles { get; init; }
    public required TimeSpan Elapsed { get; init; }
}

/// <summary>
/// Compare and sync for the UI, without UI: reads the base, lists both sides, makes the plan,
/// runs the chosen steps and saves the base (also after an error or a cancel).
/// </summary>
public sealed class SyncService
{
    private readonly SyncProfileStore _store;
    private readonly Func<SyncProfile, IRemoteConnector> _connectorFor;

    public SyncService(SyncProfileStore store, Func<SyncProfile, IRemoteConnector> connectorFor)
    {
        _store = store;
        _connectorFor = connectorFor;
    }

    public static IgnoreRules RulesOf(SyncProfile profile) => new(profile.Excludes);

    /// <summary>Only checks that the server lets us in and the folder exists.</summary>
    public async Task<int> TestAsync(SyncProfile profile, CancellationToken cancellation)
    {
        await using var remote = await _connectorFor(profile).ConnectAsync(cancellation).ConfigureAwait(false);
        var files = await remote.ListAsync(new IgnoreRules(["*/"]), cancellation).ConfigureAwait(false); // the root only
        return files.Count;
    }

    public async Task<SyncPreview> CompareAsync(SyncProfile profile, SyncDirection direction, CancellationToken cancellation)
    {
        var watch = Stopwatch.StartNew();
        var rules = RulesOf(profile);
        var syncBase = SyncBase.Load(_store.BaseFileOf(profile));

        // The server listing is the slow part: scan the disk meanwhile.
        var notSeen = new List<string>();
        var localTask = Task.Run(() => Core.LocalFiles.Scan(profile.LocalRoot, rules, cancellation, notSeen), cancellation);
        Dictionary<string, FileState> remote;
        TimeSpan precision;
        await using (var connection = await _connectorFor(profile).ConnectAsync(cancellation).ConfigureAwait(false))
        {
            remote = await connection.ListAsync(rules, cancellation).ConfigureAwait(false);
            precision = connection.TimePrecision;
        }

        var local = await localTask.ConfigureAwait(false);
        var plan = await Task.Run(() => SyncPlanner.Plan(syncBase.Snapshot(), local, remote, direction, rules, precision,
            path => Core.LocalFiles.HashOf(SyncPaths.ToLocal(profile.LocalRoot, path)), notSeen), cancellation).ConfigureAwait(false);

        if (plan.TouchedLocal.Count > 0)
        {
            await _baseLock.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                var fresh = SyncBase.Load(_store.BaseFileOf(profile));
                plan.ApplyTouches(fresh);
                fresh.Save(_store.BaseFileOf(profile));
            }
            finally
            {
                _baseLock.Release();
            }
        }

        return new SyncPreview
        {
            Profile = profile,
            Plan = plan,
            Direction = direction,
            LocalFiles = local.Count,
            RemoteFiles = remote.Count,
            Elapsed = watch.Elapsed,
        };
    }

    public async Task<SyncResult> RunAsync(SyncProfile profile, IReadOnlyList<SyncAction> actions, bool allowDeletes,
        IProgress<SyncProgress>? progress, CancellationToken cancellation)
    {
        var file = _store.BaseFileOf(profile);
        await _baseLock.WaitAsync(cancellation).ConfigureAwait(false);
        var syncBase = SyncBase.Load(file);
        try
        {
            var executor = new SyncExecutor(profile.LocalRoot, syncBase, _connectorFor(profile))
            {
                Parallel = Math.Clamp(profile.Parallel, 1, 16),
                AllowDeletes = allowDeletes,
            };
            return await executor.RunAsync(actions, progress, cancellation).ConfigureAwait(false);
        }
        finally
        {
            if (syncBase.IsDirty)
            {
                syncBase.Save(file);
            }

            _baseLock.Release();
        }
    }

    /// <summary>
    /// The base file is read, changed and written back by a full sync and by uploads on save, which may
    /// run at the same time: one at a time, or one would overwrite what the other recorded.
    /// </summary>
    private readonly SemaphoreSlim _baseLock = new(1, 1);

    /// <summary>
    /// Uploads files just saved in the editor — only those the server has not changed since the last sync
    /// (the same rules as «Сравнить», in the "upload only" direction). A file changed or deleted on the
    /// server, or one that exists there but was never compared, is not sent: it comes back as a conflict.
    /// Nothing is deleted anywhere.
    /// </summary>
    /// <param name="files">Full local paths; files outside the profile's folder or excluded are skipped.</param>
    /// <param name="connector">Usually a <see cref="ReusableConnector"/> kept between saves.</param>
    public async Task<SaveUploadResult> UploadSavedAsync(SyncProfile profile, IEnumerable<string> files, IRemoteConnector connector, CancellationToken cancellation)
    {
        var rules = RulesOf(profile);
        var paths = files
            .Where(f => SyncProfileStore.IsInside(f, profile.LocalRoot) && File.Exists(f))
            .Select(f => SyncPaths.FromLocal(profile.LocalRoot, f))
            .Where(p => SyncPaths.IsSafe(p) && !rules.IsIgnored(p, isDirectory: false) && !p.EndsWith(SyncPaths.TempSuffix, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var result = new SaveUploadResult();
        if (paths.Count == 0)
        {
            return result;
        }

        var local = new Dictionary<string, FileState>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            local[path] = Core.LocalFiles.StateOf(new FileInfo(SyncPaths.ToLocal(profile.LocalRoot, path)));
        }

        var remote = new Dictionary<string, FileState>(StringComparer.Ordinal);
        TimeSpan precision;
        await using (var connection = await connector.ConnectAsync(cancellation).ConfigureAwait(false))
        {
            precision = connection.TimePrecision;
            foreach (var path in paths)
            {
                if (await connection.StatAsync(path, cancellation).ConfigureAwait(false) is { } state)
                {
                    remote[path] = state;
                }
            }
        }

        var file = _store.BaseFileOf(profile);
        await _baseLock.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var syncBase = SyncBase.Load(file);
            var known = syncBase.Snapshot()
                .Where(e => local.ContainsKey(e.Key))
                .ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
            var plan = SyncPlanner.Plan(known, local, remote, SyncDirection.Upload, rules, precision,
                path => Core.LocalFiles.HashOf(SyncPaths.ToLocal(profile.LocalRoot, path)));
            plan.ApplyTouches(syncBase);

            result.Conflicts.AddRange(plan.Of(SyncActionKind.Conflict));
            var work = plan.Actions.Where(a => a.Kind is SyncActionKind.Upload or SyncActionKind.Verify).ToList();
            if (work.Count > 0)
            {
                var run = await new SyncExecutor(profile.LocalRoot, syncBase, connector) { Parallel = 1 }
                    .RunAsync(work, null, cancellation).ConfigureAwait(false);
                result.Uploaded.AddRange(run.Done.Where(a => a.Kind == SyncActionKind.Upload).Select(a => a.Path));
                result.Same.AddRange(run.Done.Where(a => a.Kind == SyncActionKind.Verify).Select(a => a.Path));
                result.Conflicts.AddRange(run.NewConflicts);
                result.Failed.AddRange(run.Failed);
                result.Cancelled = run.Cancelled;
            }

            if (syncBase.IsDirty)
            {
                syncBase.Save(file);
            }
        }
        finally
        {
            _baseLock.Release();
        }

        return result;
    }

    /// <summary>Why a saved file was not sent, for the status line.</summary>
    public static string ConflictReason(SyncAction conflict) => conflict.Conflict switch
    {
        ConflictKind.LocalChangedRemoteDeleted => L.T("sftp.conflict.remoteDeleted", "deleted on the server"),
        ConflictKind.BothNew => L.T("sftp.conflict.bothNew", "the server already has another file with this name"),
        _ => L.T("sftp.conflict.bothChanged", "changed on the server too"),
    };

    /// <summary>Files larger than this are not compared line by line.</summary>
    public const long MaxDiffBytes = 5 * 1024 * 1024;

    /// <summary>
    /// What differs between the server's and the local version of a file, as a unified diff
    /// ("-" — only on the server, "+" — only here), or a sentence when lines cannot be compared.
    /// The server's version is read into memory; nothing is written anywhere.
    /// </summary>
    public async Task<string> ConflictDiffAsync(SyncProfile profile, SyncAction action, CancellationToken cancellation)
    {
        var localPath = SyncPaths.ToLocal(profile.LocalRoot, action.Path);
        var localSize = File.Exists(localPath) ? new FileInfo(localPath).Length : -1;
        var remoteSize = action.Remote?.Size ?? -1;
        if (localSize > MaxDiffBytes || remoteSize > MaxDiffBytes)
        {
            return L.T("sftp.diff.tooBig", "The file is larger than {0} MB — not compared line by line.\nYours: {1}, on the server: {2}.", MaxDiffBytes / 1024 / 1024, Size(localSize), Size(remoteSize));
        }

        var local = localSize >= 0 ? await File.ReadAllBytesAsync(localPath, cancellation).ConfigureAwait(false) : [];
        byte[] remote = [];
        if (action.Remote is not null)
        {
            await using var connection = await _connectorFor(profile).ConnectAsync(cancellation).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            await connection.DownloadAsync(action.Path, buffer, cancellation).ConfigureAwait(false);
            remote = buffer.ToArray();
        }

        return DiffText(action.Path, remote, action.Remote is not null, local, localSize >= 0);
    }

    /// <summary>The diff of two versions of a file (testable without a server).</summary>
    public static string DiffText(string path, byte[] remote, bool remoteExists, byte[] local, bool localExists)
    {
        if (IsBinary(remote) || IsBinary(local))
        {
            return L.T("sftp.diff.binary", "A binary file — not compared line by line.\nYours: {0}, on the server: {1}.", Size(localExists ? local.Length : -1), Size(remoteExists ? remote.Length : -1));
        }

        var remoteText = remoteExists ? Atoll.Core.Files.TextFile.Decode(remote).Text : "";
        var localText = localExists ? Atoll.Core.Files.TextFile.Decode(local).Text : "";
        var lines = Atoll.Core.Editing.LineDiff.Compare(Atoll.Core.Editing.LineDiff.SplitLines(remoteText), Atoll.Core.Editing.LineDiff.SplitLines(localText));
        if (lines is null)
        {
            return L.T("sftp.diff.tooDifferent", "The versions differ in more than 2000 lines — a line-by-line comparison would show nothing.");
        }

        var diff = Atoll.Core.Editing.LineDiff.Unified(lines,
            remoteExists ? L.T("sftp.diff.server", "on the server: {0}", path) : L.T("sftp.diff.serverMissing", "on the server: (no file)"),
            localExists ? L.T("sftp.diff.local", "yours: {0}", path) : L.T("sftp.diff.localMissing", "yours: (no file)"));
        return diff.Length > 0
            ? diff
            : L.T("sftp.diff.sameText", "The text is the same — only the line endings, the encoding or the BOM differ.");
    }

    private static bool IsBinary(byte[] bytes) => Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, 8000)) >= 0;

    private static string Size(long bytes) => bytes < 0 ? L.T("sftp.size.none", "no file") : bytes < 1024 ? L.T("sftp.size.bytes", "{0} bytes", bytes) : L.T("sftp.size.kb", "{0:0.#} KB", bytes / 1024.0);

    /// <summary>"отправлено 3, скачано 2, удалено 1" for the status line.</summary>
    public static string Summary(SyncResult result)
    {
        var parts = new List<string>();
        void Add(SyncActionKind kind, string text)
        {
            var count = result.Done.Count(a => a.Kind == kind);
            if (count > 0)
            {
                parts.Add($"{text} {count}");
            }
        }

        Add(SyncActionKind.Upload, L.T("sftp.summary.uploaded", "uploaded"));
        Add(SyncActionKind.Download, L.T("sftp.summary.downloaded", "downloaded"));
        var deleted = result.Done.Count(a => a.IsDelete);
        if (deleted > 0)
        {
            parts.Add(L.T("sftp.summary.deleted", "deleted {0}", deleted));
        }

        Add(SyncActionKind.Verify, L.T("sftp.summary.same", "matched"));
        if (result.NewConflicts.Count > 0)
        {
            parts.Add(L.T("sftp.summary.differ", "differ {0}", result.NewConflicts.Count));
        }

        if (result.Failed.Count > 0)
        {
            parts.Add(L.T("sftp.summary.errors", "errors {0}", result.Failed.Count));
        }

        if (result.SkippedDeletes.Count > 0)
        {
            parts.Add(L.T("sftp.summary.deletesSkipped", "deletions skipped {0}", result.SkippedDeletes.Count));
        }

        return parts.Count == 0 ? L.T("sftp.summary.nothing", "nothing to do") : string.Join(", ", parts);
    }
}
