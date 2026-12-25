using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;

namespace SftpPlugin.Core;

/// <summary>Progress of a running sync.</summary>
public readonly record struct SyncProgress(int Done, int Total, string Path);

/// <summary>A step that did not happen, and why (shown to the user, in Russian).</summary>
public sealed record SyncFailure(SyncAction Action, string Reason);

public sealed class SyncResult
{
    public List<SyncAction> Done { get; } = new();
    public List<SyncFailure> Failed { get; } = new();

    /// <summary>Verified files that turned out different: they need the user's choice.</summary>
    public List<SyncAction> NewConflicts { get; } = new();

    /// <summary>Deletions left out because they were not confirmed.</summary>
    public List<SyncAction> SkippedDeletes { get; } = new();

    public bool Cancelled { get; set; }
}

/// <summary>
/// Carries out a <see cref="SyncPlan"/>: several connections in parallel, the base updated after every
/// file. A local file is replaced only through a temporary file next to it. On either side a file is replaced
/// or deleted only if it has not changed since the plan was made; deletions happen only when allowed.
/// </summary>
public sealed class SyncExecutor
{
    private readonly string _localRoot;
    private readonly SyncBase _base;
    private readonly IRemoteConnector _connector;

    public SyncExecutor(string localRoot, SyncBase syncBase, IRemoteConnector connector)
    {
        _localRoot = localRoot;
        _base = syncBase;
        _connector = connector;
    }

    /// <summary>Connections at once. Shared hosting often allows few: 4 is safe.</summary>
    public int Parallel { get; init; } = 4;

    /// <summary>Deletions run only when the user confirmed them in the preview.</summary>
    public bool AllowDeletes { get; init; }

    public async Task<SyncResult> RunAsync(IEnumerable<SyncAction> actions, IProgress<SyncProgress>? progress, CancellationToken cancellation)
    {
        var result = new SyncResult();
        var work = new ConcurrentQueue<SyncAction>();
        foreach (var action in actions)
        {
            switch (action.Kind)
            {
                case SyncActionKind.Conflict:
                    result.Failed.Add(new SyncFailure(action, L.T("sftp.exec.unresolved", "the conflict is not resolved")));
                    break;
                case SyncActionKind.Forget:
                    _base.Remove(action.Path);
                    result.Done.Add(action);
                    break;
                case SyncActionKind.DeleteLocal or SyncActionKind.DeleteRemote when !AllowDeletes:
                    result.SkippedDeletes.Add(action);
                    break;
                default:
                    work.Enqueue(action);
                    break;
            }
        }

        var total = work.Count;
        var done = 0;
        var gate = new object();
        string? connectError = null;
        var workers = Enumerable.Range(0, Math.Clamp(Math.Min(Parallel, total), 0, 16)).Select(_ => Task.Run(async () =>
        {
            IRemoteFiles? remote = null;
            try
            {
                while (!cancellation.IsCancellationRequested && !work.IsEmpty)
                {
                    if (remote is null)
                    {
                        try
                        {
                            remote = await _connector.ConnectAsync(cancellation).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (!cancellation.IsCancellationRequested)
                        {
                            // The server may allow fewer connections than we want: the others carry on.
                            lock (gate)
                            {
                                connectError ??= ex.Message;
                            }

                            return;
                        }
                    }

                    if (!work.TryDequeue(out var action))
                    {
                        break;
                    }

                    try
                    {
                        var conflict = await RunOneAsync(remote, action, cancellation).ConfigureAwait(false);
                        lock (gate)
                        {
                            if (conflict is not null)
                            {
                                result.NewConflicts.Add(conflict);
                            }
                            else
                            {
                                result.Done.Add(action);
                            }
                        }
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        lock (gate)
                        {
                            result.Failed.Add(new SyncFailure(action, ex.Message));
                        }

                        if (ex is not SkippedException)
                        {
                            // The connection may be broken: open a new one for the next file.
                            var broken = remote;
                            remote = null;
                            try { await broken.DisposeAsync().ConfigureAwait(false); } catch (Exception) { }
                        }
                    }

                    progress?.Report(new SyncProgress(Interlocked.Increment(ref done), total, action.Path));
                }
            }
            finally
            {
                if (remote is not null)
                {
                    await remote.DisposeAsync().ConfigureAwait(false);
                }
            }
        }, CancellationToken.None)).ToList();

        await Task.WhenAll(workers).ConfigureAwait(false);

        // Left in the queue: cancelled, or every connection failed.
        result.Cancelled = cancellation.IsCancellationRequested;
        while (work.TryDequeue(out var left))
        {
            result.Failed.Add(new SyncFailure(left, result.Cancelled ? L.T("sftp.exec.cancelled", "cancelled") : L.T("sftp.exec.noConnection", "no connection to the server: {0}", connectError)));
        }

        return result;
    }

    /// <summary>Does one step; returns a conflict instead if the files turned out different or the server's changed meanwhile.</summary>
    private async Task<SyncAction?> RunOneAsync(IRemoteFiles remote, SyncAction action, CancellationToken cancellation)
    {
        var path = action.Path;
        var full = SyncPaths.ToLocal(_localRoot, path);
        switch (action.Kind)
        {
            case SyncActionKind.Upload:
            {
                EnsureLocalUnchanged(full, action.Local);
                if (await ChangedOnServerAsync(remote, action, cancellation).ConfigureAwait(false) is { } newer)
                {
                    return newer;
                }

                var hash = LocalFiles.HashOf(full);
                FileState remoteState;
                await using (var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true))
                {
                    remoteState = await remote.UploadAsync(path, stream, cancellation).ConfigureAwait(false);
                }

                _base.Set(path, LocalFiles.StateOf(new FileInfo(full)), hash, remoteState);
                return null;
            }

            case SyncActionKind.Download:
            {
                EnsureLocalUnchanged(full, action.Local);
                var (hash, remoteState) = await DownloadToAsync(remote, path, full, action.Remote, cancellation).ConfigureAwait(false);
                _base.Set(path, LocalFiles.StateOf(new FileInfo(full)), hash, remoteState);
                return null;
            }

            case SyncActionKind.Verify:
            {
                EnsureLocalUnchanged(full, action.Local);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var sink = new HashingSink(sha))
                {
                    await remote.DownloadAsync(path, sink, cancellation).ConfigureAwait(false);
                }

                var remoteHash = Convert.ToHexStringLower(sha.GetHashAndReset());
                var localHash = LocalFiles.HashOf(full);
                if (remoteHash != localHash)
                {
                    return action with { Kind = SyncActionKind.Conflict };
                }

                _base.Set(path, LocalFiles.StateOf(new FileInfo(full)), localHash, action.Remote ?? default);
                return null;
            }

            case SyncActionKind.DeleteRemote:
                if (await ChangedOnServerAsync(remote, action, cancellation).ConfigureAwait(false) is { } changed)
                {
                    return changed;
                }

                await remote.DeleteAsync(path, cancellation).ConfigureAwait(false);
                _base.Remove(path);
                return null;

            case SyncActionKind.DeleteLocal:
                EnsureLocalUnchanged(full, action.Local);
                File.Delete(full);
                _base.Remove(path);
                return null;

            default:
                throw new InvalidOperationException(L.T("sftp.exec.cannotRun", "cannot run: {0}", action.Kind));
        }
    }

    /// <summary>
    /// The preview may have been open for a while, and someone may have edited the site meanwhile: their version
    /// must not be overwritten or deleted. Null when the server's file is still as the plan saw it.
    /// </summary>
    private static async Task<SyncAction?> ChangedOnServerAsync(IRemoteFiles remote, SyncAction action, CancellationToken cancellation)
    {
        var now = await remote.StatAsync(action.Path, cancellation).ConfigureAwait(false);
        if (action.Kind == SyncActionKind.DeleteRemote && now is null)
        {
            return null; // already gone
        }

        var same = (now, action.Remote) switch
        {
            (null, null) => true,
            ({ } n, { } planned) => n.Size == planned.Size && (n.Modified - planned.Modified).Duration() <= remote.TimePrecision,
            _ => false,
        };
        if (same)
        {
            return null;
        }

        var kind = action.Local is null ? ConflictKind.LocalDeletedRemoteChanged
            : now is null ? ConflictKind.LocalChangedRemoteDeleted
            : action.Remote is null ? ConflictKind.BothNew
            : ConflictKind.BothChanged;
        return action with { Kind = SyncActionKind.Conflict, Remote = now, Conflict = kind };
    }

    /// <summary>
    /// Writes to "name.ide-sync.tmp" and then replaces the file: an interrupted download leaves the old
    /// file intact. The file gets the server's time, so it looks the same in Explorer.
    /// </summary>
    private static async Task<(string Hash, FileState Remote)> DownloadToAsync(
        IRemoteFiles remote, string path, string full, FileState? expected, CancellationToken cancellation)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + SyncPaths.TempSuffix;
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            await using (var tee = new HashingSink(sha, file))
            {
                await remote.DownloadAsync(path, tee, cancellation).ConfigureAwait(false);
            }

            var state = expected ?? await remote.StatAsync(path, cancellation).ConfigureAwait(false)
                ?? throw new IOException(L.T("sftp.exec.goneFromServer", "the file disappeared from the server"));
            File.SetLastWriteTimeUtc(temp, state.Modified.UtcDateTime);
            File.Move(temp, full, overwrite: true);
            return (Convert.ToHexStringLower(sha.GetHashAndReset()), state);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { }
        }
    }

    /// <summary>The user may have saved the file after the preview: then it is theirs, not overwritten.</summary>
    private static void EnsureLocalUnchanged(string full, FileState? planned)
    {
        var info = new FileInfo(full);
        if (planned is null)
        {
            if (info.Exists)
            {
                throw new SkippedException(L.T("sftp.exec.appeared", "the file appeared after the preview — skipped"));
            }

            return;
        }

        if (!info.Exists)
        {
            throw new SkippedException(L.T("sftp.exec.deleted", "the file was deleted after the preview — skipped"));
        }

        var now = LocalFiles.StateOf(info);
        if (now.Size != planned.Value.Size || (now.Modified - planned.Value.Modified).Duration() > TimeSpan.FromMilliseconds(1))
        {
            throw new SkippedException(L.T("sftp.exec.changed", "the file changed after the preview — skipped"));
        }
    }

    /// <summary>A write-only stream that hashes what passes through and optionally passes it on.</summary>
    private sealed class HashingSink : Stream
    {
        private readonly IncrementalHash _hash;
        private readonly Stream? _inner;

        public HashingSink(IncrementalHash hash, Stream? inner = null)
        {
            _hash = hash;
            _inner = inner;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _hash.AppendData(buffer);
            _inner?.Write(buffer);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _hash.AppendData(buffer.Span);
            if (_inner is not null)
            {
                await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() => _inner?.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => _inner?.FlushAsync(cancellationToken) ?? Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

/// <summary>A step left out on purpose (the local file changed after the preview); the connection is fine.</summary>
public sealed class SkippedException(string message) : Exception(message);
