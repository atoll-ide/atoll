using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;

namespace AgentsPlugin.Review;

/// <summary>
/// Snapshots around the agent's turns: one before (cheap after the first), one after, and what changed.
/// The work runs off the UI thread, one snapshot at a time. A failure never stops a turn: it only means
/// no review for it.
/// </summary>
public sealed class TurnReview
{
    /// <summary>Turns whose changes can still be undone (their content is kept when the store is pruned).</summary>
    public const int KeptTurns = 20;

    private readonly SnapshotStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LinkedList<TurnChanges> _turns = new();
    private FolderSnapshot? _last;
    private bool _pruned;

    public TurnReview(SnapshotStore store) => _store = store;

    /// <summary>How long the last snapshot took.</summary>
    public TimeSpan LastSnapshotTime { get; private set; }

    /// <summary>Why the last snapshot is incomplete or failed, for a line in the chat; null when all is well.</summary>
    public string? Problem { get; private set; }

    /// <summary>
    /// Takes a first snapshot in the background (when the chat opens) so the first turn does not wait for
    /// the folder to be read.
    /// </summary>
    public Task WarmAsync(string root) => SnapshotAsync(root, null);

    /// <summary>The folder before a turn, or null when it could not be read.</summary>
    public Task<FolderSnapshot?> BeginAsync(string root) => SnapshotAsync(root, null);

    /// <summary>What the turn changed since <paramref name="before"/>, or null (nothing, or the folder could not be read).</summary>
    public async Task<TurnChanges?> EndAsync(FolderSnapshot before)
    {
        var after = await SnapshotAsync(before.Root, before);
        if (after is null)
        {
            return null;
        }

        await _gate.WaitAsync();
        try
        {
            var changes = await Task.Run(() => TurnChanges.Compare(_store, before, after));
            if (changes is not null)
            {
                _turns.AddLast(changes);
                while (_turns.Count > KeptTurns)
                {
                    _turns.RemoveFirst();
                }
            }

            return changes;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Undoes one change (off the UI thread, not during a snapshot).</summary>
    public async Task<RevertResult> RevertAsync(TurnChanges changes, FileChange file, bool force)
    {
        await _gate.WaitAsync();
        try
        {
            return await Task.Run(() => changes.Revert(file, force));
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<string> DiffAsync(TurnChanges changes, FileChange file) => Task.Run(() => changes.Diff(file));

    public Task<int> FirstChangedLineAsync(TurnChanges changes, FileChange file) => Task.Run(() => changes.FirstChangedLine(file));

    private async Task<FolderSnapshot?> SnapshotAsync(string root, FolderSnapshot? previous)
    {
        await _gate.WaitAsync();
        try
        {
            if (previous is null && _last is { } last && string.Equals(last.Root, Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
            {
                previous = last;
            }

            var time = Stopwatch.StartNew();
            var snapshot = await Task.Run(() =>
            {
                if (_pruned && _store.Size >= _store.MaxSize)
                {
                    _store.Prune(Live(previous));
                }

                var taken = _store.Take(root, previous);
                if (!_pruned)
                {
                    // Once per run, after the first snapshot: drop what earlier runs left (only the last
                    // snapshots stay), then give back the memory the first read of the folder and its index
                    // took — tens of MB for a large folder, garbage from now on.
                    _pruned = true;
                    _store.Prune([]);
                    GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                }

                return taken;
            });
            LastSnapshotTime = time.Elapsed;
            _last = snapshot;
            Problem = snapshot.StoreFull
                ? L.T("agents.review.storeFull", "The snapshot store is full ({0} MB): some changed files cannot be reverted.", _store.MaxSize / (1024 * 1024))
                : snapshot.Truncated
                    ? L.T("agents.review.tooManyFiles", "The folder has more than {0:N0} files: the agent's edits are not visible in all of them.", SnapshotStore.MaxFiles)
                    : null;
            return snapshot;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = L.T("agents.review.snapshotFailed", "The folder snapshot failed, the edits of this turn cannot be reverted:") + ex.Message;
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private List<string> Live(FolderSnapshot? previous)
    {
        var live = _turns.SelectMany(t => t.Hashes).ToList();
        if (previous is not null)
        {
            live.AddRange(previous.Files.Values.Select(f => f.Hash).OfType<string>());
        }

        return live;
    }
}
