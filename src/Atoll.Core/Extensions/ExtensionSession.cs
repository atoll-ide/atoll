using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Rpc;
using Atoll.Core.Localization;

namespace Atoll.Core.Extensions;

/// <summary>What the IDE does for an extension (requests it sends). Called on a background thread.</summary>
public interface IExtensionHostSide
{
    string? RootFolder { get; }

    bool IsDarkTheme { get; }

    /// <summary>The file in the active tab, or null.</summary>
    string? ActiveFile { get; }

    void SetStatus(string text);

    /// <summary>A message; with buttons it is a question and the text of the pressed one comes back (null: closed).</summary>
    Task<string?> ShowMessageAsync(string kind, string text, IReadOnlyList<string> buttons);

    /// <summary>One line of text; null when cancelled.</summary>
    Task<string?> AskInputAsync(string title, string prompt, string value);

    /// <summary>Opens a file; <paramref name="line"/> and <paramref name="character"/> are zero-based.</summary>
    Task OpenFileAsync(string path, int line, int character);

    void OpenDiff(string title, string path, string diff);

    /// <summary>The extension sent a new description of one of its tabs.</summary>
    void UpdateView(string viewId, JsonElement content);

    void Log(string extensionId, string text);
}

public enum ExtensionState
{
    /// <summary>Not started yet, or stopped while idle: starts on first use.</summary>
    Idle,
    Starting,
    Running,

    /// <summary>The process ended by itself; starts again on next use.</summary>
    Crashed,

    /// <summary>Crashed too many times in a row: not started again until turned off and on.</summary>
    Failed,
}

/// <summary>How to start an extension.</summary>
/// <param name="Folder">The plugin's folder: the working directory, and where a relative command is looked for.</param>
/// <param name="DataFolder">Where the extension may keep its own files (created on start).</param>
public sealed record ExtensionStart(string Id, string Version, string Folder, ProcessSpec Process, string DataFolder);

/// <summary>
/// One extension process: started on first use, introduced with "initialize", stopped with "shutdown"
/// when idle (no open tab, nothing asked for <see cref="IdleTimeout"/>) unless it wants to keep running,
/// restarted on next use after a crash — but not after <see cref="MaxCrashes"/> quick crashes in a row.
/// Requests from the extension go to <see cref="IExtensionHostSide"/>. Thread-safe.
/// </summary>
public sealed class ExtensionSession : IDisposable
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);

    /// <summary>Crashes within <see cref="QuickCrash"/> of the start that count towards giving up.</summary>
    public const int MaxCrashes = 3;

    public static readonly TimeSpan QuickCrash = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan InitializeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(2);

    private readonly ExtensionStart _start;
    private readonly IExtensionHostSide _host;
    private readonly Func<ExtensionStart, RpcConnection> _connect;
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private readonly HashSet<string> _openViews = new();
    private readonly object _lock = new();
    private RpcConnection? _connection;
    private HashSet<string> _subscriptions = new();
    private DateTime _startedUtc;
    private DateTime _lastUseUtc = DateTime.UtcNow;
    private int _quickCrashes;
    private bool _stopping;
    private bool _disposed;

    /// <param name="connect">Starts the process; tests pass an in-memory connection.</param>
    public ExtensionSession(ExtensionStart start, IExtensionHostSide host, Func<ExtensionStart, RpcConnection>? connect = null)
    {
        _start = start;
        _host = host;
        _connect = connect ?? StartProcess;
    }

    public string Id => _start.Id;

    public ExtensionState State { get; private set; } = ExtensionState.Idle;

    /// <summary>Why it crashed or did not start (with the end of its stderr); null when all is well.</summary>
    public string? Error { get; private set; }

    /// <summary>State or error changed. Background thread.</summary>
    public event Action? StateChanged;

    /// <summary>Process id while running (for measuring), else null.</summary>
    public int? ProcessId { get; private set; }

    /// <summary>Starts the process if it is not running and introduces the IDE. Throws <see cref="RpcException"/> if it cannot.</summary>
    public async Task EnsureStartedAsync(CancellationToken cancellationToken = default)
    {
        Touch();
        if (State == ExtensionState.Running && _connection is { HasExited: false })
        {
            return;
        }

        await _startLock.WaitAsync(cancellationToken);
        try
        {
            if (State == ExtensionState.Running && _connection is { HasExited: false })
            {
                return;
            }

            if (_disposed)
            {
                throw new RpcException(RpcException.Stopped, L.T("extension.disabled", "the extension is disabled"));
            }

            if (State == ExtensionState.Failed)
            {
                throw new RpcException(RpcException.Stopped, Error ?? L.T("extension.gaveUp", "the extension was stopped after several crashes in a row"));
            }

            SetState(ExtensionState.Starting, null);
            RpcConnection connection;
            try
            {
                Directory.CreateDirectory(_start.DataFolder);
                connection = _connect(_start);
            }
            catch (Exception ex) when (ex is not RpcException)
            {
                SetState(ExtensionState.Failed, L.T("extension.cannotStart", "could not start {0}: {1}", _start.Process.Command, ex.Message));
                throw new RpcException(RpcException.Stopped, Error!);
            }

            connection.StoppedMessage = L.T("extension.stoppedShort", "the extension stopped");
            connection.RequestHandler = (method, p) => Handle(method, p, request: true);
            connection.NotificationReceived += (method, p) => Handle(method, p, request: false);
            connection.Exited += () => OnExited(connection);
            lock (_lock)
            {
                _connection = connection;
                _stopping = false;
                _startedUtc = DateTime.UtcNow;
            }

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(InitializeTimeout);
                var result = await connection.RequestAsync("initialize", new
                {
                    apiVersion = 2,
                    ide = new { name = "Atoll", version = typeof(ExtensionSession).Assembly.GetName().Version?.ToString() ?? "" },
                    extension = new { id = _start.Id, version = _start.Version },
                    rootFolder = _host.RootFolder,
                    dataFolder = _start.DataFolder,
                    theme = _host.IsDarkTheme ? "dark" : "light",
                }, timeout.Token);
                _subscriptions = ReadSubscriptions(result);
            }
            catch (Exception ex)
            {
                var why = ex is OperationCanceledException ? L.T("extension.noInitialize", "did not answer initialize within 10 s") : ex.Message;
                lock (_lock)
                {
                    _stopping = true;
                }

                connection.Dispose();
                var stderr = connection.StderrTail;
                SetState(ExtensionState.Crashed, stderr.Length > 0 ? $"{why}\n{stderr}" : why);
                throw new RpcException(RpcException.Stopped, Error!);
            }

            connection.Notify("initialized", null);
            ProcessId = connection.ProcessId;
            SetState(ExtensionState.Running, null);
        }
        finally
        {
            _startLock.Release();
        }
    }

    /// <summary>A request to the extension; starts it first if needed.</summary>
    public async Task<JsonElement> RequestAsync(string method, object? parameters, CancellationToken cancellationToken = default)
    {
        await EnsureStartedAsync(cancellationToken);
        Touch();
        var connection = _connection ?? throw new RpcException(RpcException.Stopped, L.T("extension.stoppedShort", "the extension stopped"));
        try
        {
            return await connection.RequestAsync(method, parameters, cancellationToken);
        }
        finally
        {
            Touch();
        }
    }

    /// <summary>Runs one of the extension's commands.</summary>
    public Task<JsonElement> ExecuteCommandAsync(string command, CancellationToken cancellationToken = default) =>
        RequestAsync("command/execute", new { command }, cancellationToken);

    /// <summary>A tab of the extension was opened: returns its description. The process is not stopped while it is open.</summary>
    public Task<JsonElement> OpenViewAsync(string viewId, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            _openViews.Add(viewId);
        }

        return RequestAsync("view/open", new { view = viewId }, cancellationToken);
    }

    /// <summary>The tab was closed or hidden: told to the extension only if it runs.</summary>
    public void CloseView(string viewId)
    {
        lock (_lock)
        {
            _openViews.Remove(viewId);
        }

        Touch();
        if (State == ExtensionState.Running)
        {
            _connection?.Notify("view/close", new { view = viewId });
        }
    }

    /// <summary>Something happened in a tab (a click, entered text...): started if needed, the extension answers with view/update.</summary>
    public Task<JsonElement> SendViewEventAsync(string viewId, string element, string kind, object? value, CancellationToken cancellationToken = default) =>
        RequestAsync("view/event", new { view = viewId, element, kind, value }, cancellationToken);

    /// <summary>
    /// An IDE event ("file/saved", "workspace/folderChanged", "editor/activeFileChanged"): sent only to a
    /// running extension that subscribed to it in its answer to "initialize". Never starts the process.
    /// </summary>
    public void NotifyEvent(string name, object? parameters)
    {
        var connection = _connection;
        if (State == ExtensionState.Running && connection is { HasExited: false } && _subscriptions.Contains(name))
        {
            connection.Notify(name, parameters);
        }
    }

    /// <summary>Called now and then (a timer): stops the process if nothing used it for <see cref="IdleTimeout"/>.</summary>
    public bool CheckIdle(DateTime nowUtc)
    {
        lock (_lock)
        {
            if (State != ExtensionState.Running || _start.Process.KeepAlive || _openViews.Count > 0 || nowUtc - _lastUseUtc < IdleTimeout)
            {
                return false;
            }
        }

        _ = StopAsync();
        return true;
    }

    /// <summary>Asks the extension to finish ("shutdown", then "exit"), then ends the process.</summary>
    public async Task StopAsync()
    {
        RpcConnection? connection;
        lock (_lock)
        {
            connection = _connection;
            _connection = null;
            _stopping = true;
            _openViews.Clear();
        }

        ProcessId = null;
        if (connection is null)
        {
            return;
        }

        try
        {
            if (!connection.HasExited)
            {
                using var timeout = new CancellationTokenSource(ShutdownTimeout);
                await connection.RequestAsync("shutdown", null, timeout.Token);
            }
        }
        catch (Exception)
        {
            // No answer in time (a busy machine): still told to exit, and killed below if it does not.
        }

        if (!connection.HasExited)
        {
            connection.Notify("exit", null);
        }

        await connection.StopAsync(ShutdownTimeout);
        if (State != ExtensionState.Failed)
        {
            SetState(ExtensionState.Idle, null);
        }
    }

    /// <summary>
    /// Turned off or being replaced: "exit" and the process is ended now (not waiting for "shutdown"),
    /// so its files are free when this returns. The session cannot be started again.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        RpcConnection? connection;
        lock (_lock)
        {
            connection = _connection;
            _connection = null;
            _stopping = true;
            _openViews.Clear();
        }

        ProcessId = null;
        if (connection is not null)
        {
            connection.Notify("exit", null);
            connection.Dispose();
        }

        if (State != ExtensionState.Failed)
        {
            SetState(ExtensionState.Idle, null);
        }
    }

    private void Touch()
    {
        lock (_lock)
        {
            _lastUseUtc = DateTime.UtcNow;
        }
    }

    private void OnExited(RpcConnection connection)
    {
        lock (_lock)
        {
            if (_stopping || !ReferenceEquals(connection, _connection))
            {
                return; // we stopped it, or it is an old one
            }

            _connection = null;
            _openViews.Clear();
            _quickCrashes = DateTime.UtcNow - _startedUtc < QuickCrash ? _quickCrashes + 1 : 1;
        }

        ProcessId = null;
        var stderr = connection.StderrTail;
        var why = stderr.Length > 0 ? L.T("extension.exited.stderr", "the process exited by itself\n{0}", stderr) : L.T("extension.exited", "the process exited by itself");
        if (_quickCrashes >= MaxCrashes)
        {
            SetState(ExtensionState.Failed, L.T("extension.crashedTimes", "{0}\nIt crashed {1} times in a row — it is not started again until it is disabled and enabled.", why, _quickCrashes));
        }
        else
        {
            SetState(ExtensionState.Crashed, why);
        }
    }

    private void SetState(ExtensionState state, string? error)
    {
        State = state;
        Error = error;
        try
        {
            StateChanged?.Invoke();
        }
        catch (Exception)
        {
            // a broken listener must not break the session
        }
    }

    private static HashSet<string> ReadSubscriptions(JsonElement result)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("subscriptions", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name)
                {
                    set.Add(name);
                }
            }
        }

        return set;
    }

    // ---------- Requests from the extension ----------

    private object? Handle(string method, JsonElement p, bool request)
    {
        Touch();
        switch (method)
        {
            case "window/status":
                _host.SetStatus(Str(p, "text") ?? "");
                return null;
            case "log":
                _host.Log(_start.Id, Str(p, "text") ?? "");
                return null;
            case "view/update":
                _host.UpdateView(Required(p, "view"), p.TryGetProperty("content", out var content) ? content.Clone() : default);
                return null;
            case "editor/openDiff":
                _host.OpenDiff(Str(p, "title") ?? L.T("extension.diffTitle", "Changes"), Required(p, "path"), Str(p, "diff") ?? "");
                return null;
            case "editor/activeFile":
                return new { path = _host.ActiveFile };
            case "editor/openFile":
                return Later(async () =>
                {
                    await _host.OpenFileAsync(Required(p, "path"), Int(p, "line"), Int(p, "character"));
                    return null;
                });
            case "window/message":
                var buttons = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("buttons", out var b) && b.ValueKind == JsonValueKind.Array
                    ? b.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                    : new List<string>();
                var kind = Str(p, "kind") ?? "info";
                var text = Required(p, "text");
                return Later(async () => new { button = await _host.ShowMessageAsync(kind, text, buttons) });
            case "window/input":
                var title = Str(p, "title") ?? "";
                var prompt = Str(p, "prompt") ?? "";
                var value = Str(p, "value") ?? "";
                return Later(async () => new { value = await _host.AskInputAsync(title, prompt, value) });
            default:
                if (request)
                {
                    throw new RpcException(RpcException.MethodNotFound, L.T("extension.unknownMethod", "the IDE does not know the method “{0}”", method));
                }

                return null;
        }
    }

    /// <summary>A result that is ready later (dialogs wait for the user); the connection answers when it is.</summary>
    private static Task<object?> Later(Func<Task<object?>> work) => Task.Run(work);

    private static string? Str(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Required(JsonElement p, string name) =>
        Str(p, name) ?? throw new RpcException(RpcException.InvalidParams, L.T("extension.missingParam", "the parameter “{0}” is missing", name));

    private static int Int(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) && n >= 0 ? n : 0;

    private static RpcConnection StartProcess(ExtensionStart start)
    {
        var command = start.Process.Command;
        var local = Path.GetFullPath(Path.Combine(start.Folder, command));
        if (!local.StartsWith(Path.GetFullPath(start.Folder), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(L.T("extension.commandOutside", "the command points outside the plugin folder"));
        }

        var fileName = File.Exists(local) ? local : command;
        return RpcConnection.Start(fileName, start.Process.Args, start.Folder);
    }
}
