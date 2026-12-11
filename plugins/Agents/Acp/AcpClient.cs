using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Rpc;
using Atoll.Core.Localization;

namespace AgentsPlugin.Acp;

/// <summary>What the agent asks of the IDE. Called on a background thread.</summary>
public interface IAcpClientHost
{
    /// <summary>
    /// The user's choice: one of the request's option ids, or null when the request was dismissed. The token
    /// is cancelled when the turn is stopped; the answer is then "cancelled" whatever the task returns.
    /// </summary>
    Task<string?> RequestPermissionAsync(PermissionRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// The text of a file as the user sees it (with unsaved edits). <paramref name="line"/> is 1-based;
    /// with <paramref name="limit"/> only that many lines from it.
    /// </summary>
    Task<string> ReadTextFileAsync(string path, int? line, int? limit, CancellationToken cancellationToken);

    Task WriteTextFileAsync(string path, string content, CancellationToken cancellationToken);
}

/// <summary>
/// The client side of the Agent Client Protocol over one agent process (or any connection in tests):
/// sessions, prompts and their stream of updates, and answers to what the agent asks (permission, files).
/// Methods may be called from any thread; events come on a background thread.
/// </summary>
public sealed class AcpClient : IDisposable
{
    /// <summary>The protocol version this client speaks.</summary>
    public const int ProtocolVersion = 1;

    private readonly RpcConnection _rpc;
    private readonly IAcpClientHost _host;
    private readonly bool _fileAccess;

    /// <summary>A running turn per session: stopping it also answers the agent's open permission requests.</summary>
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _turns = new();

    /// <param name="fileAccess">Offer "fs/read_text_file" and "fs/write_text_file" to the agent.</param>
    public AcpClient(RpcConnection rpc, IAcpClientHost host, bool fileAccess = true)
    {
        _rpc = rpc;
        _host = host;
        _fileAccess = fileAccess;
        _rpc.StoppedMessage = L.T("agents.acp.stopped", "the agent stopped");
        _rpc.RequestHandler = OnRequest;
        _rpc.NotificationReceived += OnNotification;
        _rpc.Exited += () => Exited?.Invoke();
    }

    /// <summary>Starts the agent program in <paramref name="workingDirectory"/> and talks to it over its stdin/stdout.</summary>
    public static AcpClient Start(string fileName, IEnumerable<string> arguments, string workingDirectory,
        IReadOnlyDictionary<string, string>? environment, IAcpClientHost host, bool fileAccess = true) =>
        new(RpcConnection.Start(fileName, arguments, workingDirectory, environment, RpcFramingKind.Lines), host, fileAccess);

    /// <summary>An update of a session (session id, update). Background thread.</summary>
    public event Action<string, SessionUpdate>? Updated;

    /// <summary>The agent process ended. Background thread.</summary>
    public event Action? Exited;

    public bool HasExited => _rpc.HasExited;

    /// <summary>The last lines the agent wrote to stderr: why it failed to start or stopped.</summary>
    public string StderrTail => _rpc.StderrTail;

    public async Task<InitializeResult> InitializeAsync(string clientName, string clientVersion, CancellationToken cancellationToken = default)
    {
        var result = await _rpc.RequestAsync("initialize", new
        {
            protocolVersion = ProtocolVersion,
            clientCapabilities = new
            {
                fs = new { readTextFile = _fileAccess, writeTextFile = _fileAccess },
                terminal = false,
            },
            clientInfo = new { name = clientName, version = clientVersion },
        }, cancellationToken);
        return AcpParser.Initialize(result);
    }

    /// <summary>Signs in with an "agent" method (the agent does the rest, e.g. opens the browser).</summary>
    public Task AuthenticateAsync(string methodId, CancellationToken cancellationToken = default) =>
        _rpc.RequestAsync("authenticate", new { methodId }, cancellationToken);

    /// <summary>A new conversation working in <paramref name="folder"/> (an absolute path).</summary>
    /// <param name="mcpServers">MCP servers for the agent, in ACP's shape (<see cref="Mcp.McpServers.ForAcp"/>).</param>
    public async Task<SessionState> NewSessionAsync(string folder, IReadOnlyList<object>? mcpServers = null, CancellationToken cancellationToken = default)
    {
        var result = await _rpc.RequestAsync("session/new", new { cwd = folder, mcpServers = mcpServers ?? [] }, cancellationToken);
        return AcpParser.Session(result);
    }

    /// <summary>
    /// The agent's past conversations in <paramref name="folder"/> (only when <see cref="InitializeResult.CanListSessions"/>),
    /// page after page up to <paramref name="limit"/> entries or <paramref name="maxPages"/> requests (Codex sends
    /// small pages); newest first (ACP does not fix an order).
    /// </summary>
    public async Task<IReadOnlyList<SessionSummary>> ListSessionsAsync(string folder, int limit = 200, int maxPages = 10,
        CancellationToken cancellationToken = default)
    {
        var sessions = new List<SessionSummary>();
        string? cursor = null;
        var pages = 0;
        do
        {
            pages++;
            var result = await _rpc.RequestAsync("session/list",
                cursor is null ? new { cwd = folder } : new { cwd = folder, cursor }, cancellationToken);
            if (AcpParser.Get(result, "sessions") is { ValueKind: JsonValueKind.Array } list)
            {
                foreach (var s in list.EnumerateArray())
                {
                    if (AcpParser.Str(s, "sessionId") is { Length: > 0 } id)
                    {
                        sessions.Add(new SessionSummary(id, AcpParser.Str(s, "title"),
                            DateTimeOffset.TryParse(AcpParser.Str(s, "updatedAt"), System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null));
                    }
                }
            }

            cursor = AcpParser.Str(result, "nextCursor");
        }
        while (cursor is not null && sessions.Count < limit && pages < maxPages);

        return sessions.OrderByDescending(s => s.UpdatedAt ?? DateTimeOffset.MinValue).Take(limit).ToList();
    }

    /// <summary>Deletes a past conversation (only when <see cref="InitializeResult.CanDeleteSessions"/>); one that is gone already counts as deleted.</summary>
    public async Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        try
        {
            await _rpc.RequestAsync("session/delete", new { sessionId }, cancellationToken);
        }
        catch (RpcException ex) when (ex.Code == -32002)
        {
            // "Resource not found": ACP says to treat it as deleted.
        }
    }

    /// <summary>
    /// Resumes a saved conversation (only when <see cref="InitializeResult.CanLoadSession"/>): the agent
    /// replays it as updates before this returns.
    /// </summary>
    public async Task<SessionState> LoadSessionAsync(string sessionId, string folder, IReadOnlyList<object>? mcpServers = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _rpc.RequestAsync("session/load", new { sessionId, cwd = folder, mcpServers = mcpServers ?? [] }, cancellationToken);
        return AcpParser.Session(result, sessionId);
    }

    /// <summary>
    /// Sends a prompt and waits for the turn to end; updates come through <see cref="Updated"/> meanwhile.
    /// Cancelling the token stops the turn: the agent is told ("session/cancel"), open permission requests
    /// are answered "cancelled", and the result is the agent's answer — normally <see cref="StopReason.Cancelled"/>.
    /// </summary>
    public async Task<StopReason> PromptAsync(string sessionId, IReadOnlyList<PromptBlock> prompt, CancellationToken cancellationToken = default)
    {
        using var turn = new CancellationTokenSource();
        if (!_turns.TryAdd(sessionId, turn))
        {
            throw new InvalidOperationException(L.T("agents.acp.turnRunning", "a turn is already running in this session"));
        }

        try
        {
            using var stop = cancellationToken.Register(() =>
            {
                try { turn.Cancel(); } catch (ObjectDisposedException) { }
                _rpc.Notify("session/cancel", new { sessionId });
            });

            // Not cancelled with the token: after "session/cancel" the agent still answers the request.
            var result = await _rpc.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = prompt.Select(AcpParser.PromptBlockJson).ToArray(),
            });
            return AcpParser.StopReasonOf(result);
        }
        finally
        {
            _turns.TryRemove(sessionId, out _);
        }
    }

    public Task SetModeAsync(string sessionId, string modeId, CancellationToken cancellationToken = default) =>
        _rpc.RequestAsync("session/set_mode", new { sessionId, modeId }, cancellationToken);

    /// <summary>Changes a session setting; the agent answers with all settings (they may depend on each other).</summary>
    public async Task<IReadOnlyList<ConfigOption>> SetConfigOptionAsync(string sessionId, string configId, string value,
        CancellationToken cancellationToken = default)
    {
        var result = await _rpc.RequestAsync("session/set_config_option", new { sessionId, configId, value }, cancellationToken);
        return AcpParser.ConfigOptions(AcpParser.Get(result, "configOptions"));
    }

    public void Dispose()
    {
        foreach (var turn in _turns.Values)
        {
            try { turn.Cancel(); } catch (ObjectDisposedException) { }
        }

        _rpc.Dispose();
    }

    private void OnNotification(string method, JsonElement parameters)
    {
        if (method != "session/update"
            || AcpParser.Str(parameters, "sessionId") is not { } sessionId
            || AcpParser.Update(AcpParser.Get(parameters, "update")) is not { } update)
        {
            return;
        }

        Updated?.Invoke(sessionId, update);
    }

    private object? OnRequest(string method, JsonElement parameters) => method switch
    {
        "session/request_permission" => AnswerPermissionAsync(AcpParser.Permission(parameters)),
        "fs/read_text_file" when _fileAccess => ReadAsync(parameters),
        "fs/write_text_file" when _fileAccess => WriteAsync(parameters),
        _ => throw new RpcException(RpcException.MethodNotFound, L.T("agents.acp.unsupported", "the method {0} is not supported", method)),
    };

    private async Task<object?> AnswerPermissionAsync(PermissionRequest request)
    {
        var token = _turns.TryGetValue(request.SessionId, out var turn) ? turn.Token : CancellationToken.None;
        string? choice = null;
        try
        {
            var asking = _host.RequestPermissionAsync(request, token);
            var stopped = Task.Delay(Timeout.Infinite, token);
            if (await Task.WhenAny(asking, stopped) == asking)
            {
                choice = await asking;
            }
        }
        catch (OperationCanceledException)
        {
        }

        // A stopped turn is answered "cancelled", whatever was chosen (the protocol requires it).
        return choice is not null && !token.IsCancellationRequested && request.Options.Any(o => o.OptionId == choice)
            ? new { outcome = new { outcome = "selected", optionId = choice } }
            : new { outcome = new { outcome = "cancelled" } };
    }

    private async Task<object?> ReadAsync(JsonElement p)
    {
        var path = CheckedPath(p);
        int? line = AcpParser.Get(p, "line") is { ValueKind: JsonValueKind.Number } l ? l.GetInt32() : null;
        int? limit = AcpParser.Get(p, "limit") is { ValueKind: JsonValueKind.Number } n ? n.GetInt32() : null;
        try
        {
            return new { content = await _host.ReadTextFileAsync(path, line, limit, CancellationToken.None) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RpcException(RpcException.InvalidParams, ex.Message);
        }
    }

    private async Task<object?> WriteAsync(JsonElement p)
    {
        var path = CheckedPath(p);
        var content = AcpParser.Str(p, "content") ?? throw new RpcException(RpcException.InvalidParams, L.T("agents.acp.noContent", "no content"));
        try
        {
            await _host.WriteTextFileAsync(path, content, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RpcException(RpcException.InvalidParams, ex.Message);
        }

        return null;
    }

    /// <summary>The protocol requires absolute paths; anything else is refused rather than guessed.</summary>
    private static string CheckedPath(JsonElement p) =>
        AcpParser.Str(p, "path") is { } path && Path.IsPathFullyQualified(path)
            ? Path.GetFullPath(path)
            : throw new RpcException(RpcException.InvalidParams, L.T("agents.acp.absolutePath", "an absolute path is needed"));
}
