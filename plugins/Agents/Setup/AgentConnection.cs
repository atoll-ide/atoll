using System;
using System.Threading;
using System.Threading.Tasks;
using AgentsPlugin.Acp;
using Atoll.Core.Rpc;
using Atoll.Core.Localization;

namespace AgentsPlugin.Setup;

/// <summary>
/// One agent process, started when first needed and stopped after <see cref="IdleTimeout"/> without use
/// (never during a turn), so an open chat costs nothing while nobody talks to it. The next use starts it
/// again. Thread-safe.
/// </summary>
public sealed class AgentConnection : IDisposable
{
    /// <summary>ACP's error code for "sign in first" (Codex answers session/new with it when not signed in).</summary>
    public const int AuthRequiredCode = -32000;

    private readonly Func<AcpClient> _start;
    private readonly string _clientName;
    private readonly string _clientVersion;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Timer _idle;
    private AcpClient? _client;
    private int _turns;
    private bool _disposed;
    private volatile bool _stale;

    /// <param name="start">Starts the agent process (not yet initialized).</param>
    public AgentConnection(Func<AcpClient> start, string clientName, string clientVersion, TimeSpan idleTimeout)
    {
        _start = start;
        _clientName = clientName;
        _clientVersion = clientVersion;
        IdleTimeout = idleTimeout;
        _idle = new Timer(_ => StopIfIdle());
    }

    public TimeSpan IdleTimeout { get; }

    /// <summary>What the agent said about itself when it started last, or null before the first start.</summary>
    public InitializeResult? Info { get; private set; }

    public bool IsRunning => _client is { HasExited: false };

    /// <summary>
    /// The agent stopped: idle (the text is null) or on its own — a crash, with the last lines it wrote
    /// to stderr. Background thread.
    /// </summary>
    public event Action<string?>? Stopped;

    /// <summary>Raised for every new process, before it is used: the place to subscribe to its updates.</summary>
    public event Action<AcpClient>? Started;

    /// <summary>The running agent, started and initialized if needed.</summary>
    public async Task<AcpClient> GetAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_client is { HasExited: false } running)
            {
                ArmIdle();
                return running;
            }

            _client?.Dispose();
            _stale = false;
            var client = _start();
            _client = client;
            client.Exited += () => OnExited(client);
            Started?.Invoke(client);
            try
            {
                Info = await client.InitializeAsync(_clientName, _clientVersion, cancellationToken);
            }
            catch
            {
                _client = null;
                client.Dispose();
                throw;
            }

            if (Info.ProtocolVersion != AcpClient.ProtocolVersion)
            {
                _client = null;
                client.Dispose();
                throw new InvalidOperationException(L.T("agents.protocolMismatch", "the agent speaks another version of the ACP protocol ({0}), the IDE — {1}", Info.ProtocolVersion, AcpClient.ProtocolVersion));
            }

            ArmIdle();
            return client;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Marks a turn: the agent is not stopped for idleness until it ends (dispose the result).</summary>
    public IDisposable BeginTurn()
    {
        Interlocked.Increment(ref _turns);
        _idle.Change(Timeout.Infinite, Timeout.Infinite);
        return new TurnScope(this);
    }

    /// <summary>The agent wants the user to sign in first.</summary>
    public static bool IsAuthRequired(Exception ex) => ex is RpcException { Code: AuthRequiredCode };

    /// <summary>Stops the agent now (it starts again on the next use).</summary>
    public void Stop()
    {
        _gate.Wait();
        try
        {
            StopLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// What the process was started with changed (the proxy): it stops as soon as no turn runs, and the next use
    /// starts a new one. Does not wait.
    /// </summary>
    public void RenewWhenFree()
    {
        if (_client is not null)
        {
            _stale = true;
            ArmIdle();
        }
    }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            _disposed = true;
            _idle.Dispose();
            StopLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void StopLocked()
    {
        if (_client is not { } client)
        {
            return;
        }

        _client = null;
        client.Dispose();
        Stopped?.Invoke(null);
    }

    private void ArmIdle()
    {
        if (Volatile.Read(ref _turns) == 0 && !_disposed)
        {
            _idle.Change(_stale ? TimeSpan.Zero : IdleTimeout, Timeout.InfiniteTimeSpan);
        }
    }

    private void StopIfIdle()
    {
        if (!_gate.Wait(0))
        {
            return; // being started or used right now: the next use arms the timer again
        }

        try
        {
            if (Volatile.Read(ref _turns) == 0)
            {
                StopLocked();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnExited(AcpClient client)
    {
        // Only a process that went away by itself: Stop and Dispose clear _client first.
        if (Interlocked.CompareExchange(ref _client, null, client) == client)
        {
            var tail = client.StderrTail;
            client.Dispose();
            Stopped?.Invoke(tail.Length > 0 ? tail : L.T("agents.exited", "the agent exited"));
        }
    }

    private void EndTurn()
    {
        if (Interlocked.Decrement(ref _turns) == 0)
        {
            ArmIdle();
        }
    }

    private sealed class TurnScope(AgentConnection owner) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                owner.EndTurn();
            }
        }
    }
}
