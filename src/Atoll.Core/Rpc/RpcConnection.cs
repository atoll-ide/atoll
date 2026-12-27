using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Atoll.Core.Rpc;

/// <summary>An error response from the other side (or the other side went away).</summary>
[PluginApi]
public sealed class RpcException : Exception
{
    public RpcException(int code, string message) : base(message) => Code = code;

    public int Code { get; }

    /// <summary>JSON-RPC: the method is not known to the other side.</summary>
    public const int MethodNotFound = -32601;

    /// <summary>JSON-RPC: invalid parameters.</summary>
    public const int InvalidParams = -32602;

    /// <summary>The request was cancelled (LSP's code, used for both).</summary>
    public const int RequestCancelled = -32800;

    /// <summary>The process ended before answering.</summary>
    public const int Stopped = -32099;
}

/// <summary>
/// JSON-RPC 2.0 over two streams, with LSP framing or one message per line (see <see cref="RpcFramingKind"/>): the stdin/stdout of a child process (language
/// server, extension) or anything else (in-memory pipes in tests). Messages go out in the order they
/// were sent (one writer loop), so a change notification always reaches the other side before the
/// request that follows it. Incoming notifications and requests are raised on a background thread.
/// </summary>
public sealed class RpcConnection : IDisposable
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Process? _process;
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly Channel<byte[]> _outgoing = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly ConcurrentQueue<string> _stderrTail = new();
    private int _nextId;
    private int _exitRaised;

    private readonly RpcFramingKind _framing;

    /// <summary>Talks over the given streams: reads <paramref name="input"/>, writes <paramref name="output"/>.</summary>
    public RpcConnection(Stream input, Stream output, RpcFramingKind framing = RpcFramingKind.ContentLength)
        : this(input, output, null, framing)
    {
    }

    private RpcConnection(Stream input, Stream output, Process? process, RpcFramingKind framing)
    {
        _input = input;
        _output = output;
        _process = process;
        _framing = framing;

        if (process is not null)
        {
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => OnExited();
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is { Length: > 0 } line)
                {
                    _stderrTail.Enqueue(line);
                    while (_stderrTail.Count > 20 && _stderrTail.TryDequeue(out var dropped) && dropped is not null)
                    {
                    }
                }
            };
            process.BeginErrorReadLine();
        }

        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(WriteLoopAsync);
    }

    /// <summary>A notification from the other side (method, params). Background thread.</summary>
    [PluginApi]
    public event Action<string, JsonElement>? NotificationReceived;

    /// <summary>The other side ended (process exit, closed stream, broken message). Raised once. Background thread.</summary>
    [PluginApi]
    public event Action? Exited;

    /// <summary>
    /// Answers requests from the other side (method, params) → result; null is a valid result. May return
    /// a <see cref="Task{TResult}"/> of object? to answer later. Throwing <see cref="RpcException"/> answers
    /// with that error; any other exception answers with a null result. Background thread.
    /// </summary>
    [PluginApi]
    public Func<string, JsonElement, object?>? RequestHandler { get; set; }

    /// <summary>The message requests fail with once the other side has gone.</summary>
    [PluginApi]
    public string StoppedMessage { get; set; } = "the process stopped";

    [PluginApi]
    public bool HasExited => _exitRaised == 1 || (_process?.HasExited ?? false);

    /// <summary>The process id, or null without a process.</summary>
    public int? ProcessId => _process?.Id;

    /// <summary>Last lines the process wrote to stderr (for error messages); empty without a process.</summary>
    [PluginApi]
    public string StderrTail => string.Join("\n", _stderrTail);

    /// <summary>Starts a process and talks to it over its stdin/stdout; it ends with the IDE.</summary>
    [PluginApi]
    public static RpcConnection Start(string fileName, IEnumerable<string> arguments, string workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null, RpcFramingKind framing = RpcFramingKind.ContentLength)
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
        return new RpcConnection(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, process, framing);
    }

    [PluginApi]
    public Task<JsonElement> RequestAsync(string method, object? parameters, CancellationToken cancellationToken = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;

        Send(Message(method, parameters, id));

        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() =>
            {
                if (_pending.TryRemove(id, out var pending))
                {
                    pending.TrySetCanceled(cancellationToken);
                    if (_framing == RpcFramingKind.ContentLength)
                    {
                        Notify("$/cancelRequest", new { id }); // LSP's; ACP cancels a turn with its own "session/cancel"
                    }
                }
            });
        }

        if (HasExited)
        {
            Fail(id);
        }

        return completion.Task;
    }

    [PluginApi]
    public void Notify(string method, object? parameters) => Send(Message(method, parameters, null));

    /// <summary>"params" is left out when there are none (JSON-RPC allows only an object or an array there).</summary>
    private static Dictionary<string, object> Message(string method, object? parameters, int? id)
    {
        var message = new Dictionary<string, object> { ["jsonrpc"] = "2.0" };
        if (id is { } value)
        {
            message["id"] = value;
        }

        message["method"] = method;
        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        return message;
    }

    [PluginApi]
    public void Dispose()
    {
        _outgoing.Writer.TryComplete();
        if (_process is null)
        {
            // The write loop closes the output once the queued messages ("exit") are written.
            try { _input.Dispose(); } catch (Exception) { }
            OnExited();
            return;
        }

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(1000); // its files are free once this returns (an update can replace them)
            }
        }
        catch (Exception)
        {
            // already gone
        }

        _process.Dispose();
    }

    /// <summary>Waits for the process to end on its own, then kills it.</summary>
    public async Task StopAsync(TimeSpan grace)
    {
        if (_process is not null)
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
        Log("->", json);
        _outgoing.Writer.TryWrite(RpcFraming.Frame(json, _framing));
    }

    /// <summary>
    /// With the IDE_LSP_LOG environment variable set to a file path, every message to and from the
    /// language servers, extensions, agents and debug adapters is appended there: for finding out why one does not answer as expected.
    /// </summary>
    private static readonly string? LogPath = Environment.GetEnvironmentVariable("IDE_LSP_LOG") is { Length: > 0 } path ? path : null;

    private static readonly object LogLock = new();

    private static bool _logHeaderWritten;

    internal static void Log(string direction, ReadOnlySpan<byte> json)
    {
        if (LogPath is null)
        {
            return;
        }

        var text = $"{DateTime.Now:HH:mm:ss.fff} {direction} {System.Text.Encoding.UTF8.GetString(json)}{Environment.NewLine}";
        lock (LogLock)
        {
            // Everything goes in, file texts and answers of agents too (docs/SECURITY.md, S11): said once, on top.
            if (!_logHeaderWritten)
            {
                _logHeaderWritten = true;
                text = $"# {DateTime.Now:yyyy-MM-dd HH:mm} IDE_LSP_LOG: all traffic with language servers, extensions, agents and debug adapters — " +
                       $"it contains the text of your files. Do not publish it, and delete it when it is no longer needed.{Environment.NewLine}" + text;
            }

            try
            {
                File.AppendAllText(LogPath, text);
            }
            catch (IOException)
            {
                // a log that cannot be written is not worth breaking the connection for
            }
        }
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
            // The other side went away; the read loop reports it.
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
            var lines = _framing == RpcFramingKind.Lines ? new LineMessageReader(_input) : null;
            while (await (lines is null ? RpcFraming.ReadMessageAsync(_input) : lines.ReadMessageAsync()) is { } body)
            {
                Log("<-", body);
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
            // Broken stream or JSON: treat as the end of the other side.
        }

        OnExited();
    }

    private void Dispatch(JsonElement root)
    {
        var hasMethod = root.TryGetProperty("method", out var methodElement);
        var hasId = root.TryGetProperty("id", out var idElement);

        if (!hasMethod && hasId)
        {
            // A response to one of our requests.
            if (idElement.ValueKind == JsonValueKind.Number && _pending.TryRemove(idElement.GetInt32(), out var pending))
            {
                if (root.TryGetProperty("error", out var error))
                {
                    var code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 0;
                    var message = error.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
                    pending.TrySetException(new RpcException(code, message));
                }
                else
                {
                    pending.TrySetResult(root.TryGetProperty("result", out var result) ? result : default);
                }
            }

            return;
        }

        if (!hasMethod)
        {
            return;
        }

        var method = methodElement.GetString() ?? "";
        var parameters = root.TryGetProperty("params", out var p) ? p : default;

        if (hasId)
        {
            object? result;
            try
            {
                result = RequestHandler?.Invoke(method, parameters);
            }
            catch (RpcException ex)
            {
                SendError(idElement, ex);
                return;
            }
            catch (Exception)
            {
                result = null; // answer anyway, the other side may wait for it
            }

            if (result is Task<object?> later)
            {
                // Answered when the work is done (e.g. on the UI thread), reading goes on meanwhile.
                var id = idElement;
                _ = later.ContinueWith(t =>
                {
                    if (t.Exception?.InnerException is RpcException error)
                    {
                        SendError(id, error);
                    }
                    else
                    {
                        SendResponse(id, t.IsCompletedSuccessfully ? t.Result : null);
                    }
                }, TaskScheduler.Default);
                return;
            }

            SendResponse(idElement, result);
            return;
        }

        try
        {
            NotificationReceived?.Invoke(method, parameters);
        }
        catch (Exception)
        {
            // A handler failed; keep reading.
        }
    }

    private void SendResponse(JsonElement id, object? result) => SendReply(id, writer =>
    {
        writer.WritePropertyName("result");
        if (result is null)
        {
            writer.WriteNullValue(); // "result": null must be there
        }
        else
        {
            JsonSerializer.Serialize(writer, result, result.GetType(), JsonOptions);
        }
    });

    private void SendError(JsonElement id, RpcException error) => SendReply(id, writer =>
    {
        writer.WriteStartObject("error");
        writer.WriteNumber("code", error.Code);
        writer.WriteString("message", error.Message);
        writer.WriteEndObject();
    });

    private void SendReply(JsonElement id, Action<Utf8JsonWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WritePropertyName("id");
            id.WriteTo(writer);
            body(writer);
            writer.WriteEndObject();
        }

        var json = buffer.ToArray();
        Log("->", json);
        _outgoing.Writer.TryWrite(RpcFraming.Frame(json, _framing));
    }

    private void Fail(int id)
    {
        if (_pending.TryRemove(id, out var pending))
        {
            pending.TrySetException(new RpcException(RpcException.Stopped, StoppedMessage));
        }
    }

    private void OnExited()
    {
        if (Interlocked.Exchange(ref _exitRaised, 1) == 1)
        {
            return;
        }

        foreach (var id in _pending.Keys)
        {
            Fail(id);
        }

        _outgoing.Writer.TryComplete();
        Exited?.Invoke();
    }
}
