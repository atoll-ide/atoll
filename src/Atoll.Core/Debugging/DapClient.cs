using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;

namespace Atoll.Core.Debugging;

/// <summary>
/// A debug adapter as typed requests and events over a <see cref="DapConnection"/>. Without UI: the debug
/// session in the window drives it. Events are raised on the connection's background thread.
/// </summary>
public sealed class DapClient : IDisposable
{
    private readonly TaskCompletionSource _initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DapClient(DapConnection connection)
    {
        Connection = connection;
        connection.EventReceived += OnEvent;
        connection.Exited += () =>
        {
            _initialized.TrySetException(new DapException("initialize", StoppedText(connection)) { AdapterStopped = true });
            AdapterExited?.Invoke();
        };
        connection.RequestHandler = OnRequest;
    }

    public DapConnection Connection { get; }

    /// <summary>What the adapter supports; empty until <see cref="InitializeAsync"/> returned.</summary>
    public DapCapabilities Capabilities { get; private set; } = new();

    /// <summary>The adapter is ready for breakpoints ("initialized").</summary>
    public event Action? Initialized;

    public event Action<DapStoppedEvent>? Stopped;

    public event Action<DapContinuedEvent>? Continued;

    public event Action<DapOutputEvent>? Output;

    public event Action<DapThreadEvent>? ThreadChanged;

    public event Action<DapBreakpointEvent>? BreakpointChanged;

    /// <summary>The program ended with this exit code ("exited"); "terminated" follows.</summary>
    public event Action<int>? ProgramExited;

    /// <summary>The debugging session ended ("terminated"): the IDE disconnects. The bool: the adapter asks to restart.</summary>
    public event Action<bool>? Terminated;

    /// <summary>The adapter process ended.</summary>
    public event Action? AdapterExited;

    /// <summary>An event the client does not turn into a typed one (name, body): "module", "loadedSource", "process", "capabilities"…</summary>
    public event Action<string, JsonElement>? OtherEvent;

    /// <summary>
    /// Starts the program in a terminal for the adapter ("runInTerminal"). Without it the request is refused
    /// and adapters start the program themselves (without keyboard input).
    /// </summary>
    public Func<DapRunInTerminalArguments, Task<DapRunInTerminalResult>>? RunInTerminal { get; set; }

    /// <summary>
    /// Starts a child session the adapter asks for ("startDebugging": request, configuration) — js-debug debugs
    /// the program itself in one. Answered at once; the child starts in the background. Without it the request
    /// is refused and the adapter is told the IDE cannot do it.
    /// </summary>
    public Action<string, JsonObject>? StartDebugging { get; set; }

    /// <summary>The first request. <paramref name="adapterId"/> is the debugger's type, e.g. "debugpy".</summary>
    public async Task<DapCapabilities> InitializeAsync(string adapterId, string? locale = null, CancellationToken cancellationToken = default)
    {
        var body = await Connection.RequestAsync("initialize", new
        {
            clientID = "atoll",
            clientName = "Atoll",
            adapterID = adapterId,
            locale,
            linesStartAt1 = true,
            columnsStartAt1 = true,
            pathFormat = "path",
            supportsVariableType = true,
            supportsVariablePaging = true,
            supportsRunInTerminalRequest = RunInTerminal is not null,
            supportsProgressReporting = false,
            supportsInvalidatedEvent = false,
            supportsMemoryReferences = false,
            supportsArgsCanBeInterpretedByShell = false,
            supportsStartDebuggingRequest = StartDebugging is not null,
        }, cancellationToken);
        Capabilities = DapJson.Read<DapCapabilities>(body);
        return Capabilities;
    }

    /// <summary>
    /// Starts debugging in the order the protocol asks for: sends "launch" (or "attach") with the
    /// configuration, waits for "initialized", calls <paramref name="configure"/> (breakpoints, exception
    /// filters), sends "configurationDone", and only then waits for the launch response — adapters such as
    /// debugpy answer "launch" after "configurationDone", so waiting for it first would hang.
    /// </summary>
    /// <param name="request">"launch" or "attach".</param>
    /// <param name="timeout">How long to wait for "initialized" (adapters that compile first need longer).</param>
    public async Task StartAsync(string request, JsonObject configuration, Func<Task> configure, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (request is not ("launch" or "attach"))
        {
            throw new ArgumentException("request must be launch or attach", nameof(request));
        }

        var start = Connection.RequestAsync(request, configuration, cancellationToken);
        using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            var delay = Task.Delay(timeout, waiting.Token);
            var first = await Task.WhenAny(_initialized.Task, start, delay);
            if (first == start && !start.IsCompletedSuccessfully)
            {
                await start; // the launch failed: its error
            }

            // "noDebug": the adapter may just run the program and answer, without "initialized" (debugpy does):
            // there is nothing to configure then.
            if (first == start && configuration["noDebug"] is JsonValue flag && flag.TryGetValue<bool>(out var noDebug) && noDebug
                && !_initialized.Task.IsCompleted)
            {
                return;
            }

            if (!_initialized.Task.IsCompleted)
            {
                // The launch succeeded first, or nothing yet: "initialized" may still come.
                first = await Task.WhenAny(_initialized.Task, delay);
                if (first == delay)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new DapException(request, L.T("debug.notReady", "the debugger did not get ready in {0} s", (int)timeout.TotalSeconds));
                }
            }

            waiting.Cancel(); // stop the delay
            await _initialized.Task; // the adapter stopped while waiting: its error
        }

        await configure();
        if (Capabilities.SupportsConfigurationDoneRequest)
        {
            await Connection.RequestAsync("configurationDone", null, cancellationToken);
        }

        await start;
    }

    /// <summary>Replaces all breakpoints of one file; the answer is in the same order as asked.</summary>
    public async Task<IReadOnlyList<DapBreakpoint>> SetBreakpointsAsync(string path, IReadOnlyList<DapSourceBreakpoint> breakpoints,
        CancellationToken cancellationToken = default)
    {
        var body = await Connection.RequestAsync("setBreakpoints", new
        {
            source = new { name = System.IO.Path.GetFileName(path), path },
            breakpoints = breakpoints.Select(b => new
            {
                line = b.Line,
                column = b.Column,
                condition = Capabilities.SupportsConditionalBreakpoints ? b.Condition : null,
                hitCondition = Capabilities.SupportsHitConditionalBreakpoints ? b.HitCondition : null,
                logMessage = Capabilities.SupportsLogPoints ? b.LogMessage : null,
            }).ToArray(),
            lines = breakpoints.Select(b => b.Line).ToArray(), // deprecated, some adapters still read it
            sourceModified = false,
        }, cancellationToken);
        return DapJson.ReadList<DapBreakpoint>(body, "breakpoints");
    }

    /// <summary>Which exceptions to stop on: filter ids from <see cref="DapCapabilities.ExceptionBreakpointFilters"/>.</summary>
    public Task SetExceptionBreakpointsAsync(IReadOnlyList<string> filters, CancellationToken cancellationToken = default) =>
        Connection.RequestAsync("setExceptionBreakpoints", new { filters }, cancellationToken);

    public async Task<IReadOnlyList<DapThread>> ThreadsAsync(CancellationToken cancellationToken = default) =>
        DapJson.ReadList<DapThread>(await Connection.RequestAsync("threads", null, cancellationToken), "threads");

    /// <summary>Frames of a stopped thread, from <paramref name="startFrame"/>; the total if the adapter knows it.</summary>
    public async Task<(IReadOnlyList<DapStackFrame> Frames, int? Total)> StackTraceAsync(int threadId, int startFrame = 0, int levels = 50,
        CancellationToken cancellationToken = default)
    {
        var body = await Connection.RequestAsync("stackTrace", new { threadId, startFrame, levels }, cancellationToken);
        int? total = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("totalFrames", out var t) && t.ValueKind == JsonValueKind.Number
            ? t.GetInt32() : null;
        return (DapJson.ReadList<DapStackFrame>(body, "stackFrames"), total);
    }

    public async Task<IReadOnlyList<DapScope>> ScopesAsync(int frameId, CancellationToken cancellationToken = default) =>
        DapJson.ReadList<DapScope>(await Connection.RequestAsync("scopes", new { frameId }, cancellationToken), "scopes");

    /// <summary>Children of a scope, variable or result; <paramref name="start"/>/<paramref name="count"/> — a page of indexed children.</summary>
    public async Task<IReadOnlyList<DapVariable>> VariablesAsync(int variablesReference, int? start = null, int? count = null,
        CancellationToken cancellationToken = default)
    {
        var body = await Connection.RequestAsync("variables", new
        {
            variablesReference,
            filter = start is null ? null : "indexed",
            start,
            count,
        }, cancellationToken);
        return DapJson.ReadList<DapVariable>(body, "variables");
    }

    /// <summary>
    /// Evaluates an expression in a frame. <paramref name="context"/>: "watch", "repl" (the debug console),
    /// "hover" or "clipboard".
    /// </summary>
    public async Task<DapEvaluateResult> EvaluateAsync(string expression, int? frameId, string context,
        CancellationToken cancellationToken = default) =>
        DapJson.Read<DapEvaluateResult>(await Connection.RequestAsync("evaluate", new { expression, frameId, context }, cancellationToken));

    /// <summary>The exception <paramref name="threadId"/> stopped on (only when the adapter supports "exceptionInfo").</summary>
    public async Task<DapExceptionInfo> ExceptionInfoAsync(int threadId, CancellationToken cancellationToken = default) =>
        DapJson.Read<DapExceptionInfo>(await Connection.RequestAsync("exceptionInfo", new { threadId }, cancellationToken));

    /// <summary>Changes a variable's value; the new value as the adapter shows it.</summary>
    public async Task<DapVariable> SetVariableAsync(int variablesReference, string name, string value,
        CancellationToken cancellationToken = default)
    {
        var body = await Connection.RequestAsync("setVariable", new { variablesReference, name, value }, cancellationToken);
        var result = DapJson.Read<DapVariable>(body);
        result.Name = name;
        return result;
    }

    public Task ContinueAsync(int threadId, CancellationToken cancellationToken = default) =>
        Connection.RequestAsync("continue", new { threadId }, cancellationToken);

    /// <summary>Step over.</summary>
    public Task NextAsync(int threadId, CancellationToken cancellationToken = default) =>
        Connection.RequestAsync("next", new { threadId }, cancellationToken);

    public Task StepInAsync(int threadId, CancellationToken cancellationToken = default) =>
        Connection.RequestAsync("stepIn", new { threadId }, cancellationToken);

    public Task StepOutAsync(int threadId, CancellationToken cancellationToken = default) =>
        Connection.RequestAsync("stepOut", new { threadId }, cancellationToken);

    public Task PauseAsync(int threadId, CancellationToken cancellationToken = default) =>
        Connection.RequestAsync("pause", new { threadId }, cancellationToken);

    /// <summary>Asks the program to end gracefully (only with <see cref="DapCapabilities.SupportsTerminateRequest"/>).</summary>
    public Task TerminateAsync(CancellationToken cancellationToken = default) =>
        Connection.RequestAsync("terminate", new { }, cancellationToken);

    /// <summary>
    /// Ends the session. <paramref name="terminateDebuggee"/>: also end the program (the default for a
    /// launched program; an attached one is left running).
    /// </summary>
    public Task DisconnectAsync(bool terminateDebuggee, CancellationToken cancellationToken = default) =>
        Connection.RequestAsync("disconnect", new { restart = false, terminateDebuggee }, cancellationToken);

    public void Dispose() => Connection.Dispose();

    private void OnEvent(string name, JsonElement body)
    {
        switch (name)
        {
            case "initialized":
                if (_initialized.TrySetResult())
                {
                    Initialized?.Invoke();
                }

                break;
            case "stopped":
                Stopped?.Invoke(DapJson.Read<DapStoppedEvent>(body));
                break;
            case "continued":
                Continued?.Invoke(DapJson.Read<DapContinuedEvent>(body));
                break;
            case "output":
                Output?.Invoke(DapJson.Read<DapOutputEvent>(body));
                break;
            case "thread":
                ThreadChanged?.Invoke(DapJson.Read<DapThreadEvent>(body));
                break;
            case "breakpoint":
                BreakpointChanged?.Invoke(DapJson.Read<DapBreakpointEvent>(body));
                break;
            case "exited":
                ProgramExited?.Invoke(body.ValueKind == JsonValueKind.Object && body.TryGetProperty("exitCode", out var code)
                                      && code.ValueKind == JsonValueKind.Number ? code.GetInt32() : 0);
                break;
            case "terminated":
                // "restart" is any value the adapter wants back; only whether it is there matters here.
                Terminated?.Invoke(body.ValueKind == JsonValueKind.Object && body.TryGetProperty("restart", out var restart)
                                   && restart.ValueKind is not (JsonValueKind.Null or JsonValueKind.False or JsonValueKind.Undefined));
                break;
            default:
                OtherEvent?.Invoke(name, body);
                break;
        }
    }

    private object? OnRequest(string command, JsonElement arguments)
    {
        if (command == "runInTerminal" && RunInTerminal is { } run)
        {
            return RunAsync(run, DapJson.Read<DapRunInTerminalArguments>(arguments));
        }

        if (command == "startDebugging" && StartDebugging is { } startDebugging)
        {
            var request = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("request", out var r) && r.ValueKind == JsonValueKind.String
                ? r.GetString() ?? "launch" : "launch";
            var configuration = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("configuration", out var c) && c.ValueKind == JsonValueKind.Object
                ? JsonNode.Parse(c.GetRawText()) as JsonObject : null;
            startDebugging(request, configuration ?? throw new InvalidOperationException("startDebugging without a configuration"));
            return null;
        }

        throw new InvalidOperationException(L.T("debug.request.unsupported", "the IDE does not support “{0}”", command));
    }

    private static async Task<object?> RunAsync(Func<DapRunInTerminalArguments, Task<DapRunInTerminalResult>> run, DapRunInTerminalArguments arguments)
    {
        if (arguments.Args.Count == 0)
        {
            throw new InvalidOperationException(L.T("debug.runInTerminal.empty", "nothing to run"));
        }

        var result = await run(arguments);
        return new { processId = result.ProcessId, shellProcessId = result.ShellProcessId };
    }

    private static string StoppedText(DapConnection connection) =>
        connection.StderrTail is { Length: > 0 } tail
            ? L.T("debug.adapterStoppedWith", "the debugger stopped: {0}", tail)
            : L.T("debug.adapterStopped", "the debugger stopped");
}
