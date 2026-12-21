using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Atoll.Core.Localization;
using Atoll.Core.Rpc;

namespace Atoll.Core.Debugging;

/// <summary>A request the debug adapter answered with "success": false, or the adapter went away.</summary>
public sealed class DapException : Exception
{
    public DapException(string command, string message, JsonElement body = default) : base(message)
    {
        Command = command;
        Body = body;
    }

    /// <summary>The request that failed, e.g. "evaluate".</summary>
    public string Command { get; }

    /// <summary>The response's body (an "error" with details), or undefined.</summary>
    public JsonElement Body { get; }

    /// <summary>The adapter ended before answering.</summary>
    public bool AdapterStopped { get; init; }
}

/// <summary>
/// The Debug Adapter Protocol's base protocol over two streams: the same "Content-Length" framing as LSP
/// (<see cref="RpcFraming"/>), but its own messages — every message has a "seq" and a "type" (request,
/// response, event); a response names the request by "request_seq" and says "success". The adapter may
/// also send requests to us (runInTerminal, startDebugging): <see cref="RequestHandler"/> answers them.
/// Messages go out in the order they were sent; events and requests are raised on a background thread,
/// one at a time, in the order they came.
/// </summary>
public sealed class DapConnection : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = RpcConnection.JsonOptions;

    private readonly Process? _process;
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly Channel<byte[]> _outgoing = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<int, (string Command, TaskCompletionSource<JsonElement> Completion)> _pending = new();
    private readonly ConcurrentQueue<string> _stderrTail = new();
    private int _seq;
    private int _exitRaised;

    /// <summary>Talks over the given streams: reads <paramref name="input"/>, writes <paramref name="output"/>.</summary>
    public DapConnection(Stream input, Stream output) : this(input, output, null)
    {
    }

    private DapConnection(Stream input, Stream output, Process? process)
    {
        _input = input;
        _output = output;
        _process = process;

        if (process is not null)
        {
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => OnExited();
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is { Length: > 0 } line)
                {
                    _stderrTail.Enqueue(line);
                    while (_stderrTail.Count > 20 && _stderrTail.TryDequeue(out string? _))
                    {
                    }
                }
            };
            process.BeginErrorReadLine();
        }

        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(WriteLoopAsync);
    }

    /// <summary>An event from the adapter (name, body; the body may be undefined). Background thread.</summary>
    public event Action<string, JsonElement>? EventReceived;

    /// <summary>The adapter ended (process exit, closed stream, broken message). Raised once. Background thread.</summary>
    public event Action? Exited;

    /// <summary>The process is a server started by <see cref="StartServerAsync"/>: it does not exit when a session ends.</summary>
    private bool IsServer { get; init; }

    /// <summary>
    /// Answers requests from the adapter (command, arguments) → body; null is an empty body. May return a
    /// <see cref="Task{TResult}"/> of object? to answer later. Throwing answers with "success": false and
    /// the exception's message. Without a handler every request is refused. Background thread.
    /// </summary>
    public Func<string, JsonElement, object?>? RequestHandler { get; set; }

    public bool HasExited => _exitRaised == 1 || (_process?.HasExited ?? false);

    /// <summary>The process id, or null without a process.</summary>
    public int? ProcessId => _process?.Id;

    /// <summary>Last lines the adapter wrote to stderr (for error messages); empty without a process.</summary>
    public string StderrTail => string.Join("\n", _stderrTail);

    /// <summary>Starts an adapter and talks to it over its stdin/stdout; it ends with the IDE.</summary>
    public static DapConnection Start(string fileName, IEnumerable<string> arguments, string workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        if (environment is not null)
        {
            foreach (var (name, value) in environment)
            {
                info.Environment[name] = value;
            }
        }

        var process = Process.Start(info) ?? throw new InvalidOperationException($"could not start {fileName}");
        ChildProcessJob.Add(process); // ends with the IDE, even after a crash
        return new DapConnection(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, process);
    }

    /// <summary>
    /// Connects to an adapter that listens on the named pipe <paramref name="pipeName"/> of this machine, retrying while
    /// it starts (it was told the name on its command line). The pipe closing is the adapter ending.
    /// </summary>
    public static async Task<DapConnection> ConnectPipeAsync(string pipeName, TimeSpan timeout, Func<bool>? gaveUp = null,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pipe = new System.IO.Pipes.NamedPipeClientStream(".", pipeName, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attempt.CancelAfter(TimeSpan.FromMilliseconds(500));
                await pipe.ConnectAsync(attempt.Token);
                return new DapConnection(pipe, pipe);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or TimeoutException && !cancellationToken.IsCancellationRequested)
            {
                await pipe.DisposeAsync();
                if (DateTime.UtcNow >= deadline || gaveUp?.Invoke() == true)
                {
                    throw new TimeoutException(L.T("dap.pipeTimeout", "the debugger did not open its pipe in {0} s", (int)timeout.TotalSeconds));
                }

                await Task.Delay(200, cancellationToken);
            }
        }
    }

    /// <summary>A pipe name nobody uses, for an adapter that talks over a named pipe.</summary>
    public static string FreePipeName() => "atoll-dap-" + Guid.NewGuid().ToString("N");

    /// <summary>A TCP port on 127.0.0.1 nobody listens on now, for an adapter that is a server.</summary>
    public static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>
    /// Starts an adapter that is a server (it was told to listen on 127.0.0.1:<paramref name="port"/>) and connects
    /// to it once it listens; the connection owns the process, which ends with it and with the IDE.
    /// </summary>
    public static async Task<DapConnection> StartServerAsync(string fileName, IEnumerable<string> arguments, string workingDirectory,
        IReadOnlyDictionary<string, string>? environment, int port, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            info.Environment[name] = value;
        }

        var process = Process.Start(info) ?? throw new InvalidOperationException($"could not start {fileName}");
        ChildProcessJob.Add(process);
        var said = new ConcurrentQueue<string>();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is { Length: > 0 } line && said.Count < 20)
            {
                said.Enqueue(line);
            }
        };
        process.BeginOutputReadLine();

        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attempt.CancelAfter(TimeSpan.FromSeconds(2));
                await socket.ConnectAsync(System.Net.IPAddress.Loopback, port, attempt.Token);
                var stream = new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                return new DapConnection(stream, stream, process) { IsServer = true };
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                socket.Dispose();
            }

            if (process.HasExited || DateTime.UtcNow > deadline)
            {
                var output = string.Join(" ", said);
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                process.Dispose();
                throw new TimeoutException(output.Length > 0
                    ? L.T("dap.serverNotListening.output", "the debugger did not start listening on port {0}: {1}", port, output)
                    : L.T("dap.serverNotListening", "the debugger did not start listening on port {0}", port));
            }

            await Task.Delay(100, cancellationToken);
        }
    }

    /// <summary>
    /// Sends a request and waits for its response's body (undefined when it has none). A response with
    /// "success": false throws <see cref="DapException"/>. Cancelling stops waiting; the adapter is not told
    /// (its "cancel" request is optional and mostly unsupported).
    /// </summary>
    public Task<JsonElement> RequestAsync(string command, object? arguments = null, CancellationToken cancellationToken = default)
    {
        var seq = Interlocked.Increment(ref _seq);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[seq] = (command, completion);

        var message = new Dictionary<string, object> { ["seq"] = seq, ["type"] = "request", ["command"] = command };
        if (arguments is not null)
        {
            message["arguments"] = arguments;
        }

        Send(message);

        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() =>
            {
                if (_pending.TryRemove(seq, out var pending))
                {
                    pending.Completion.TrySetCanceled(cancellationToken);
                }
            });
        }

        if (HasExited)
        {
            Fail(seq);
        }

        return completion.Task;
    }

    public void Dispose()
    {
        _outgoing.Writer.TryComplete();
        if (_process is null)
        {
            try { _input.Dispose(); } catch (Exception) { }
            OnExited();
            return;
        }

        try { _input.Dispose(); } catch (Exception) { } // a server's socket; a pipe of the process goes with it anyway
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(1000);
            }
        }
        catch (Exception)
        {
            // already gone
        }

        _process.Dispose();
    }

    /// <summary>
    /// Connects to an adapter that already listens on <paramref name="host"/>:<paramref name="port"/> (debugpy started
    /// with "--listen": the program carries its adapter). The socket closing is the adapter ending.
    /// </summary>
    public static async Task<DapConnection> ConnectAsync(string host, int port, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await socket.ConnectAsync(host, port, limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            socket.Dispose();
            throw new TimeoutException(L.T("dap.connectTimeout", "nothing answers at {0}:{1}", host, port));
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            socket.Dispose();
            throw new IOException(L.T("dap.connectFailed", "could not connect to {0}:{1} — is the program waiting for the debugger? ({2})", host, port, ex.Message), ex);
        }

        var stream = new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
        return new DapConnection(stream, stream);
    }

    /// <summary>Waits for the adapter to end on its own (after "disconnect"), then kills it.</summary>
    public async Task StopAsync(TimeSpan grace)
    {
        // A server waits for the next session forever: there is no exit to wait for.
        if (_process is not null && !IsServer)
        {
            try
            {
                using var timeout = new CancellationTokenSource(grace);
                await _process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        Dispose();
    }

    private void Send(object message)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        RpcConnection.Log("dap->", json);
        _outgoing.Writer.TryWrite(RpcFraming.Frame(json));
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var message in _outgoing.Reader.ReadAllAsync())
            {
                await _output.WriteAsync(message);
                await _output.FlushAsync();
            }
        }
        catch (Exception)
        {
            // The adapter went away; the read loop reports it.
        }

        if (_process is null)
        {
            try { _output.Dispose(); } catch (Exception) { }
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await RpcFraming.ReadMessageAsync(_input) is { } body)
            {
                RpcConnection.Log("dap<-", body);
                JsonElement root;
                using (var document = JsonDocument.Parse(body))
                {
                    root = document.RootElement.Clone();
                }

                Dispatch(root);
            }
        }
        catch (Exception)
        {
            // Broken stream or JSON: treat as the end of the adapter.
        }

        OnExited();
    }

    private void Dispatch(JsonElement root)
    {
        var type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        switch (type)
        {
            case "response":
                OnResponse(root);
                break;
            case "event":
                var name = root.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
                var body = root.TryGetProperty("body", out var b) ? b : default;
                try
                {
                    EventReceived?.Invoke(name, body);
                }
                catch (Exception)
                {
                    // A handler failed; keep reading.
                }

                break;
            case "request":
                OnRequest(root);
                break;
        }
    }

    private void OnResponse(JsonElement root)
    {
        if (!root.TryGetProperty("request_seq", out var requestSeq) || requestSeq.ValueKind != JsonValueKind.Number
            || !_pending.TryRemove(requestSeq.GetInt32(), out var pending))
        {
            return;
        }

        var body = root.TryGetProperty("body", out var b) ? b : default;
        var success = root.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
        if (success)
        {
            pending.Completion.TrySetResult(body);
            return;
        }

        pending.Completion.TrySetException(new DapException(pending.Command, ErrorText(root, body), body));
    }

    /// <summary>
    /// What to show for a failed request: the body's "error.format" with its {variables} filled in (the
    /// detailed text), otherwise the short "message".
    /// </summary>
    internal static string ErrorText(JsonElement response, JsonElement body)
    {
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
            && error.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String)
        {
            var text = format.GetString() ?? "";
            if (error.TryGetProperty("variables", out var variables) && variables.ValueKind == JsonValueKind.Object)
            {
                foreach (var variable in variables.EnumerateObject())
                {
                    text = text.Replace("{" + variable.Name + "}", variable.Value.ValueKind == JsonValueKind.String
                        ? variable.Value.GetString() : variable.Value.GetRawText(), StringComparison.Ordinal);
                }
            }

            if (text.Length > 0)
            {
                return text;
            }
        }

        return response.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
            ? message.GetString() ?? "" : "";
    }

    private void OnRequest(JsonElement root)
    {
        var seq = root.TryGetProperty("seq", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : 0;
        var command = root.TryGetProperty("command", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
        var arguments = root.TryGetProperty("arguments", out var a) ? a : default;

        if (RequestHandler is not { } handler)
        {
            SendResponse(seq, command, false, null, "not supported");
            return;
        }

        object? result;
        try
        {
            result = handler(command, arguments);
        }
        catch (Exception ex)
        {
            SendResponse(seq, command, false, null, ex.Message);
            return;
        }

        if (result is Task<object?> later)
        {
            _ = later.ContinueWith(task =>
            {
                if (task.IsCompletedSuccessfully)
                {
                    SendResponse(seq, command, true, task.Result, null);
                }
                else
                {
                    SendResponse(seq, command, false, null, task.Exception?.InnerException?.Message ?? "cancelled");
                }
            }, TaskScheduler.Default);
            return;
        }

        SendResponse(seq, command, true, result, null);
    }

    private void SendResponse(int requestSeq, string command, bool success, object? body, string? message)
    {
        var response = new Dictionary<string, object>
        {
            ["seq"] = Interlocked.Increment(ref _seq),
            ["type"] = "response",
            ["request_seq"] = requestSeq,
            ["success"] = success,
            ["command"] = command,
        };
        if (message is not null)
        {
            response["message"] = message;
        }

        if (body is not null)
        {
            response["body"] = body;
        }

        Send(response);
    }

    private void Fail(int seq)
    {
        if (_pending.TryRemove(seq, out var pending))
        {
            var tail = StderrTail;
            pending.Completion.TrySetException(new DapException(pending.Command,
                tail.Length > 0 ? L.T("debug.adapterStoppedWith", "the debugger stopped: {0}", tail) : L.T("debug.adapterStopped", "the debugger stopped"))
            {
                AdapterStopped = true,
            });
        }
    }

    private void OnExited()
    {
        if (Interlocked.Exchange(ref _exitRaised, 1) == 1)
        {
            return;
        }

        foreach (var seq in _pending.Keys)
        {
            Fail(seq);
        }

        _outgoing.Writer.TryComplete();
        Exited?.Invoke();
    }
}
