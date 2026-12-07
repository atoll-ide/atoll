using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Files;

namespace SftpPlugin.Core;

/// <summary>
/// Keeps one connection open between uses for a while (uploads on save come one by one: a new SSH or
/// TLS handshake for every Ctrl+S would cost more than the file). A connection that failed in any
/// operation is not kept.
/// </summary>
public sealed class ReusableConnector : IRemoteConnector, IAsyncDisposable
{
    private readonly IRemoteConnector _inner;
    private readonly TimeSpan _idle;
    private readonly object _gate = new();
    private IRemoteFiles? _kept;
    private Timer? _timer;
    private bool _disposed;

    public ReusableConnector(IRemoteConnector inner, TimeSpan idle)
    {
        _inner = inner;
        _idle = idle;
    }

    /// <summary>A connection is waiting to be reused (for tests and the status line).</summary>
    public bool HasIdleConnection
    {
        get
        {
            lock (_gate)
            {
                return _kept is not null;
            }
        }
    }

    public async Task<IRemoteFiles> ConnectAsync(CancellationToken cancellation)
    {
        IRemoteFiles? kept;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            kept = _kept;
            _kept = null;
            _timer?.Dispose();
            _timer = null;
        }

        return new Lease(this, kept ?? await _inner.ConnectAsync(cancellation).ConfigureAwait(false));
    }

    private async ValueTask ReturnAsync(IRemoteFiles connection, bool broken)
    {
        lock (_gate)
        {
            if (!broken && !_disposed && _kept is null)
            {
                _kept = connection;
                _timer = new Timer(_ => _ = CloseIdleAsync(), null, _idle, Timeout.InfiniteTimeSpan);
                return;
            }
        }

        await SafeDisposeAsync(connection).ConfigureAwait(false);
    }

    private async Task CloseIdleAsync()
    {
        IRemoteFiles? kept;
        lock (_gate)
        {
            kept = _kept;
            _kept = null;
            _timer?.Dispose();
            _timer = null;
        }

        if (kept is not null)
        {
            await SafeDisposeAsync(kept).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _disposed = true;
        }

        await CloseIdleAsync().ConfigureAwait(false);
    }

    private static async ValueTask SafeDisposeAsync(IRemoteFiles connection)
    {
        try
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // already gone
        }
    }

    /// <summary>The connection as the caller sees it: disposing gives it back.</summary>
    private sealed class Lease(ReusableConnector owner, IRemoteFiles inner) : IRemoteFiles
    {
        private bool _broken;
        private bool _returned;

        public TimeSpan TimePrecision => inner.TimePrecision;

        public Task<Dictionary<string, FileState>> ListAsync(IgnoreRules rules, CancellationToken cancellation) =>
            Watch(() => inner.ListAsync(rules, cancellation));

        public Task<FileState?> StatAsync(string path, CancellationToken cancellation) =>
            Watch(() => inner.StatAsync(path, cancellation));

        public Task<FileState> UploadAsync(string path, Stream content, CancellationToken cancellation) =>
            Watch(() => inner.UploadAsync(path, content, cancellation));

        public Task DownloadAsync(string path, Stream destination, CancellationToken cancellation) =>
            Watch(async () => { await inner.DownloadAsync(path, destination, cancellation).ConfigureAwait(false); return true; });

        public Task DeleteAsync(string path, CancellationToken cancellation) =>
            Watch(async () => { await inner.DeleteAsync(path, cancellation).ConfigureAwait(false); return true; });

        private async Task<T> Watch<T>(Func<Task<T>> operation)
        {
            try
            {
                return await operation().ConfigureAwait(false);
            }
            catch
            {
                // Even a "permission denied" may have left the protocol mid-answer: do not reuse.
                _broken = true;
                throw;
            }
        }

        public ValueTask DisposeAsync()
        {
            if (_returned)
            {
                return ValueTask.CompletedTask;
            }

            _returned = true;
            return owner.ReturnAsync(inner, _broken);
        }
    }
}
