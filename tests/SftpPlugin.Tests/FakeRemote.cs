using System.Collections.Concurrent;
using Atoll.Core.Files;
using SftpPlugin.Core;

namespace SftpPlugin.Tests;

/// <summary>A server in memory with its own clock, far from the local one.</summary>
internal sealed class FakeRemote : IRemoteConnector
{
    public ConcurrentDictionary<string, (byte[] Content, DateTimeOffset Modified)> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>The server's clock: 3 hours and 17 seconds behind, to prove nothing compares it with ours.</summary>
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow.AddHours(-3).AddSeconds(-17);

    public int MaxConnections { get; set; } = int.MaxValue;
    public int OpenConnections;
    public int TotalConnections;
    public HashSet<string> FailOn { get; } = new();

    public void Put(string path, string text)
    {
        Now = Now.AddSeconds(5);
        Files[path] = (System.Text.Encoding.UTF8.GetBytes(text), Now);
    }

    public string Text(string path) => System.Text.Encoding.UTF8.GetString(Files[path].Content);

    public Task<IRemoteFiles> ConnectAsync(CancellationToken cancellation)
    {
        if (Interlocked.Increment(ref OpenConnections) > MaxConnections)
        {
            Interlocked.Decrement(ref OpenConnections);
            throw new InvalidOperationException("too many connections");
        }

        Interlocked.Increment(ref TotalConnections);
        return Task.FromResult<IRemoteFiles>(new Connection(this));
    }

    private sealed class Connection(FakeRemote server) : IRemoteFiles
    {
        public TimeSpan TimePrecision => TimeSpan.FromSeconds(1);

        public Task<Dictionary<string, FileState>> ListAsync(IgnoreRules rules, CancellationToken cancellation) =>
            Task.FromResult(server.Files
                .Where(p => !rules.IsIgnored(p.Key, false))
                .ToDictionary(p => p.Key, p => new FileState(p.Value.Content.Length, p.Value.Modified), StringComparer.Ordinal));

        public Task<FileState?> StatAsync(string path, CancellationToken cancellation) =>
            Task.FromResult<FileState?>(server.Files.TryGetValue(path, out var f) ? new FileState(f.Content.Length, f.Modified) : null);

        public async Task<FileState> UploadAsync(string path, Stream content, CancellationToken cancellation)
        {
            Fail(path);
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellation);
            lock (server)
            {
                server.Now = server.Now.AddSeconds(1);
                server.Files[path] = (buffer.ToArray(), server.Now);
                return new FileState(buffer.Length, server.Now);
            }
        }

        public async Task DownloadAsync(string path, Stream destination, CancellationToken cancellation)
        {
            Fail(path);
            await destination.WriteAsync(server.Files[path].Content, cancellation);
        }

        public Task DeleteAsync(string path, CancellationToken cancellation)
        {
            Fail(path);
            server.Files.TryRemove(path, out _);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Decrement(ref server.OpenConnections);
            return ValueTask.CompletedTask;
        }

        private void Fail(string path)
        {
            if (server.FailOn.Contains(path))
            {
                throw new InvalidOperationException("permission denied");
            }
        }
    }
}
