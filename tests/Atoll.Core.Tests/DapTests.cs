using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Atoll.Core.Debugging;
using Atoll.Core.Rpc;

namespace Atoll.Core.Tests;

/// <summary>
/// A debug adapter written against the raw protocol, behaving like debugpy: "initialized" comes after
/// "launch", and the launch response only after "configurationDone".
/// </summary>
internal sealed class FakeAdapter : IDisposable
{
    private readonly Stream _in;
    private readonly Stream _out;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _seq;
    private int _pendingLaunchSeq = -1;

    public FakeAdapter(Stream input, Stream output)
    {
        _in = input;
        _out = output;
        _ = Task.Run(LoopAsync);
    }

    /// <summary>Commands in the order they came, with their arguments.</summary>
    public ConcurrentQueue<(string Command, JsonElement Arguments)> Received { get; } = new();

    /// <summary>Answers to our own requests (runInTerminal), by command.</summary>
    public ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> Answers { get; } = new();

    public bool SendInitialized { get; set; } = true;

    public bool ConditionalBreakpoints { get; set; }

    /// <summary>Stop on a breakpoint right after "configurationDone" (false: a root that only starts children, as js-debug's).</summary>
    public bool StopAfterConfiguration { get; set; } = true;

    /// <summary>Why it stops after "configurationDone" ("exception": "exceptionInfo" says what was thrown).</summary>
    public string StopReason { get; set; } = "breakpoint";

    /// <summary>Close the streams on "launch": the adapter "crashes".</summary>
    public bool CrashOnLaunch { get; set; }

    /// <summary>Leave "disconnect" without an answer, as js-debug does after its browser was closed by hand.</summary>
    public bool IgnoreDisconnect { get; set; }

    public IEnumerable<string> Commands => Received.Select(r => r.Command);

    public void Dispose()
    {
        _in.Dispose();
        _out.Dispose();
    }

    public Task EventAsync(string name, object? body) =>
        WriteAsync(new Dictionary<string, object?> { ["seq"] = Interlocked.Increment(ref _seq), ["type"] = "event", ["event"] = name, ["body"] = body });

    public Task RequestAsync(string command, object arguments)
    {
        Answers[command] = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        return WriteAsync(new Dictionary<string, object?>
        {
            ["seq"] = Interlocked.Increment(ref _seq), ["type"] = "request", ["command"] = command, ["arguments"] = arguments,
        });
    }

    private async Task LoopAsync()
    {
        try
        {
            while (await RpcFraming.ReadMessageAsync(_in) is { } bytes)
            {
                var message = JsonDocument.Parse(bytes).RootElement.Clone();
                if (message.GetProperty("type").GetString() == "response")
                {
                    if (Answers.TryGetValue(message.GetProperty("command").GetString()!, out var answer))
                    {
                        answer.TrySetResult(message);
                    }

                    continue;
                }

                var command = message.GetProperty("command").GetString()!;
                var arguments = message.TryGetProperty("arguments", out var a) ? a : default;
                Received.Enqueue((command, arguments));
                if (IgnoreDisconnect && command == "disconnect")
                {
                    continue;
                }

                await HandleAsync(message.GetProperty("seq").GetInt32(), command, arguments);
            }
        }
        catch (Exception)
        {
            // closed
        }
    }

    private async Task HandleAsync(int seq, string command, JsonElement arguments)
    {
        switch (command)
        {
            case "initialize":
                await RespondAsync(seq, command, new
                {
                    supportsConfigurationDoneRequest = true,
                    supportsConditionalBreakpoints = ConditionalBreakpoints,
                    supportsEvaluateForHovers = true,
                    supportsExceptionInfoRequest = true,
                    exceptionBreakpointFilters = new object[]
                    {
                        new { filter = "raised", label = "Raised Exceptions", @default = false },
                        new { filter = "uncaught", label = "Uncaught Exceptions", @default = true },
                    },
                    someFutureField = new { x = 1 },
                });
                break;
            case "launch":
            case "attach":
                if (CrashOnLaunch)
                {
                    Dispose();
                    return;
                }

                if (arguments.TryGetProperty("console", out var console) && console.GetString() == "integratedTerminal")
                {
                    await RequestAsync("runInTerminal", new { kind = "integrated", cwd = "C:\\work", args = new[] { "python", "app.py" }, env = new { A = "1" } });
                }

                if (arguments.TryGetProperty("noDebug", out var noDebug) && noDebug.ValueKind == JsonValueKind.True)
                {
                    await RespondAsync(seq, command, null); // runs at once, no configuration — as debugpy does
                    break;
                }

                _pendingLaunchSeq = seq; // answered after configurationDone, as debugpy does
                if (SendInitialized)
                {
                    await EventAsync("initialized", null);
                }

                break;
            case "setBreakpoints":
                var breakpoints = arguments.GetProperty("breakpoints").EnumerateArray()
                    .Select((b, i) => (object)new { id = i + 1, verified = b.GetProperty("line").GetInt32() != 99, line = b.GetProperty("line").GetInt32() + (b.GetProperty("line").GetInt32() == 4 ? 1 : 0) })
                    .ToArray();
                await RespondAsync(seq, command, new { breakpoints });
                break;
            case "setExceptionBreakpoints":
                await RespondAsync(seq, command, null);
                break;
            case "configurationDone":
                await RespondAsync(seq, command, null);
                if (_pendingLaunchSeq >= 0)
                {
                    await RespondAsync(_pendingLaunchSeq, "launch", null);
                    if (!StopAfterConfiguration)
                    {
                        break;
                    }

                    await EventAsync("stopped", StopReason == "exception"
                        ? new { reason = "exception", threadId = 1, allThreadsStopped = true, hitBreakpointIds = Array.Empty<int>(), description = (string?)"Paused on exception" }
                        : new { reason = "breakpoint", threadId = 1, allThreadsStopped = true, hitBreakpointIds = new[] { 1 }, description = (string?)null });
                }

                break;
            case "exceptionInfo":
                await RespondAsync(seq, command, new
                {
                    exceptionId = "Error", breakMode = "unhandled",
                    description = "Error: cannot parse bad\n    at parse (app.js:3:11)",
                });
                break;
            case "threads":
                await RespondAsync(seq, command, new { threads = new object[] { new { id = 1, name = "MainThread" }, new { id = "broken", name = 5 } } });
                break;
            case "stackTrace":
                await RespondAsync(seq, command, new
                {
                    stackFrames = new object[]
                    {
                        new { id = 10, name = "main", line = 5, column = 1, source = new { name = "app.py", path = "C:\\work\\app.py" } },
                        new { id = 11, name = "<module>", line = 9, column = 1, source = new { name = "app.py", path = "C:\\work\\app.py" } },
                    },
                    totalFrames = 2,
                });
                break;
            case "scopes":
                await RespondAsync(seq, command, new { scopes = new object[] { new { name = "Locals", variablesReference = 100, expensive = false, presentationHint = "locals" } } });
                break;
            case "variables":
                await RespondAsync(seq, command, new
                {
                    variables = new object[]
                    {
                        new { name = "count", value = "3", type = "int", variablesReference = 0, evaluateName = "count" },
                        new { name = "items", value = "[1, 2, 3]", type = "list", variablesReference = 101, indexedVariables = 3 },
                    },
                });
                break;
            case "evaluate":
                if (arguments.GetProperty("expression").GetString() == "missing")
                {
                    await WriteAsync(new Dictionary<string, object?>
                    {
                        ["seq"] = Interlocked.Increment(ref _seq), ["type"] = "response", ["request_seq"] = seq, ["success"] = false,
                        ["command"] = command, ["message"] = "evaluate failed",
                        ["body"] = new { error = new { id = 1, format = "name '{name}' is not defined", variables = new { name = "missing" } } },
                    });
                }
                else
                {
                    await RespondAsync(seq, command, new { result = "6", type = "int", variablesReference = 0 });
                }

                break;
            case "continue":
                await RespondAsync(seq, command, new { allThreadsContinued = true });
                await EventAsync("continued", new { threadId = 1, allThreadsContinued = true });
                await EventAsync("output", new { category = "stdout", output = "привет\n" });
                await EventAsync("exited", new { exitCode = 3 });
                await EventAsync("terminated", null);
                break;
            case "disconnect":
                await RespondAsync(seq, command, null);
                break;
            default:
                await WriteAsync(new Dictionary<string, object?>
                {
                    ["seq"] = Interlocked.Increment(ref _seq), ["type"] = "response", ["request_seq"] = seq, ["success"] = false,
                    ["command"] = command, ["message"] = "unknown command",
                });
                break;
        }
    }

    private Task RespondAsync(int requestSeq, string command, object? body) => WriteAsync(new Dictionary<string, object?>
    {
        ["seq"] = Interlocked.Increment(ref _seq), ["type"] = "response", ["request_seq"] = requestSeq, ["success"] = true,
        ["command"] = command, ["body"] = body,
    });

    private async Task WriteAsync(Dictionary<string, object?> message)
    {
        if (message.TryGetValue("body", out var body) && body is null)
        {
            message.Remove("body");
        }

        var bytes = RpcFraming.Frame(JsonSerializer.SerializeToUtf8Bytes(message));
        await _writeLock.WaitAsync();
        try
        {
            await _out.WriteAsync(bytes);
            await _out.FlushAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }
}

public sealed class DapTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DapClient _client;
    private readonly FakeAdapter _adapter;

    public DapTests()
    {
        var (adapterIn, toAdapter) = TestPipe.Create();
        var (clientIn, toClient) = TestPipe.Create();
        _client = new DapClient(new DapConnection(clientIn, toAdapter));
        _adapter = new FakeAdapter(adapterIn, toClient);
    }

    public void Dispose()
    {
        _client.Dispose();
        _adapter.Dispose();
    }

    private async Task StartAsync(JsonObject? configuration = null, Func<Task>? configure = null)
    {
        await _client.InitializeAsync("fake").WaitAsync(Wait);
        await _client.StartAsync("launch", configuration ?? new JsonObject { ["program"] = "app.py" },
            configure ?? (() => _client.SetBreakpointsAsync("C:\\work\\app.py", new[] { new DapSourceBreakpoint { Line = 5 } })),
            Wait).WaitAsync(Wait);
    }

    [Fact]
    public async Task An_adapter_on_a_named_pipe_is_reached_once_it_opens_it()
    {
        var name = DapConnection.FreePipeName();
        var server = Task.Run(async () =>
        {
            await Task.Delay(400); // the adapter takes a while to start: the IDE keeps trying meanwhile
            var pipe = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut, 1,
                System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
            await pipe.WaitForConnectionAsync();
            return pipe;
        });

        using var connection = await DapConnection.ConnectPipeAsync(name, TimeSpan.FromSeconds(10));
        await using var adapterSide = await server;
        Assert.True(adapterSide.IsConnected);
        Assert.False(connection.HasExited);
    }

    [Fact]
    public async Task A_named_pipe_nobody_opens_gives_up_when_the_adapter_is_gone()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => DapConnection.ConnectPipeAsync(DapConnection.FreePipeName(), TimeSpan.FromSeconds(30), () => true));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10)); // its console closed: no waiting for the whole timeout
    }

    [Fact]
    public async Task Without_debugging_the_launch_answer_is_enough()
    {
        var configured = false;
        await StartAsync(new JsonObject { ["program"] = "app.py", ["noDebug"] = true }, () => { configured = true; return Task.CompletedTask; });

        Assert.False(configured); // no breakpoints to send: the program runs as it is
        Assert.DoesNotContain("configurationDone", _adapter.Commands);
    }

    [Fact]
    public async Task Initialize_reads_capabilities_and_skips_unknown_fields()
    {
        var capabilities = await _client.InitializeAsync("fake").WaitAsync(Wait);

        Assert.True(capabilities.SupportsConfigurationDoneRequest);
        Assert.True(capabilities.SupportsEvaluateForHovers);
        Assert.False(capabilities.SupportsLogPoints);
        Assert.Equal(new[] { "raised", "uncaught" }, capabilities.ExceptionBreakpointFilters.Select(f => f.Filter));
        Assert.True(capabilities.ExceptionBreakpointFilters[1].Default);

        var arguments = _adapter.Received.Single().Arguments;
        Assert.Equal("fake", arguments.GetProperty("adapterID").GetString());
        Assert.True(arguments.GetProperty("linesStartAt1").GetBoolean());
        Assert.Equal("path", arguments.GetProperty("pathFormat").GetString());
        Assert.False(arguments.GetProperty("supportsRunInTerminalRequest").GetBoolean());
    }

    [Fact]
    public async Task Start_sends_breakpoints_after_initialized_and_waits_for_launch_after_configuration_done()
    {
        var stopped = new TaskCompletionSource<DapStoppedEvent>();
        _client.Stopped += e => stopped.TrySetResult(e);

        await StartAsync(new JsonObject { ["program"] = "app.py", ["justMyCode"] = true });

        Assert.Equal(new[] { "initialize", "launch", "setBreakpoints", "configurationDone" }, _adapter.Commands);
        var launch = _adapter.Received.ElementAt(1).Arguments;
        Assert.Equal("app.py", launch.GetProperty("program").GetString());
        Assert.True(launch.GetProperty("justMyCode").GetBoolean());

        var e = await stopped.Task.WaitAsync(Wait);
        Assert.Equal("breakpoint", e.Reason);
        Assert.Equal(1, e.ThreadId);
        Assert.True(e.AllThreadsStopped);
        Assert.Equal(new[] { 1 }, e.HitBreakpointIds);
    }

    [Fact]
    public async Task Breakpoints_come_back_in_order_with_moved_lines_and_unsupported_conditions_are_not_sent()
    {
        IReadOnlyList<DapBreakpoint>? set = null;
        await StartAsync(configure: async () => set = await _client.SetBreakpointsAsync("C:\\work\\app.py", new[]
        {
            new DapSourceBreakpoint { Line = 4, Condition = "x > 1" },
            new DapSourceBreakpoint { Line = 99 },
        }));

        Assert.NotNull(set);
        Assert.Equal(new int?[] { 5, 99 }, set!.Select(b => b.Line));
        Assert.Equal(new[] { true, false }, set.Select(b => b.Verified));

        var arguments = _adapter.Received.Single(r => r.Command == "setBreakpoints").Arguments;
        Assert.Equal("C:\\work\\app.py", arguments.GetProperty("source").GetProperty("path").GetString());
        Assert.Equal("app.py", arguments.GetProperty("source").GetProperty("name").GetString());
        Assert.False(arguments.GetProperty("breakpoints")[0].TryGetProperty("condition", out _)); // the adapter does not support it
    }

    [Fact]
    public async Task Conditions_are_sent_when_supported()
    {
        _adapter.ConditionalBreakpoints = true;
        await StartAsync(configure: () => _client.SetBreakpointsAsync("C:\\work\\app.py", new[] { new DapSourceBreakpoint { Line = 4, Condition = "x > 1" } }));

        var arguments = _adapter.Received.Single(r => r.Command == "setBreakpoints").Arguments;
        Assert.Equal("x > 1", arguments.GetProperty("breakpoints")[0].GetProperty("condition").GetString());
    }

    [Fact]
    public async Task Threads_frames_scopes_and_variables_are_read_and_a_broken_item_is_skipped()
    {
        await StartAsync();

        var threads = await _client.ThreadsAsync().WaitAsync(Wait);
        Assert.Equal("MainThread", Assert.Single(threads).Name);

        var (frames, total) = await _client.StackTraceAsync(1).WaitAsync(Wait);
        Assert.Equal(2, total);
        Assert.Equal(new[] { "main", "<module>" }, frames.Select(f => f.Name));
        Assert.Equal("C:\\work\\app.py", frames[0].Source?.Path);
        Assert.Equal(5, frames[0].Line);

        var scope = Assert.Single(await _client.ScopesAsync(frames[0].Id).WaitAsync(Wait));
        Assert.Equal(100, scope.VariablesReference);
        Assert.Equal("locals", scope.PresentationHint);

        var variables = await _client.VariablesAsync(scope.VariablesReference).WaitAsync(Wait);
        Assert.Equal("3", variables[0].Value);
        Assert.Equal("count", variables[0].EvaluateName);
        Assert.Equal(101, variables[1].VariablesReference);
        Assert.Equal(3, variables[1].IndexedVariables);
    }

    [Fact]
    public async Task Evaluate_returns_the_value_and_an_error_with_its_variables_filled_in()
    {
        await StartAsync();

        var result = await _client.EvaluateAsync("count * 2", 10, "watch").WaitAsync(Wait);
        Assert.Equal("6", result.Result);

        var error = await Assert.ThrowsAsync<DapException>(() => _client.EvaluateAsync("missing", 10, "repl").WaitAsync(Wait));
        Assert.Equal("name 'missing' is not defined", error.Message);
        Assert.Equal("evaluate", error.Command);
        Assert.False(error.AdapterStopped);
    }

    [Fact]
    public async Task Continue_brings_continued_output_exit_code_and_terminated()
    {
        var output = new TaskCompletionSource<DapOutputEvent>();
        var exited = new TaskCompletionSource<int>();
        var terminated = new TaskCompletionSource<bool>();
        var continued = new TaskCompletionSource<DapContinuedEvent>();
        _client.Output += e => output.TrySetResult(e);
        _client.ProgramExited += code => exited.TrySetResult(code);
        _client.Terminated += restart => terminated.TrySetResult(restart);
        _client.Continued += e => continued.TrySetResult(e);
        await StartAsync();

        await _client.ContinueAsync(1).WaitAsync(Wait);

        Assert.True((await continued.Task.WaitAsync(Wait)).AllThreadsContinued);
        var text = await output.Task.WaitAsync(Wait);
        Assert.Equal("stdout", text.Category);
        Assert.Equal("привет\n", text.Output);
        Assert.Equal(3, await exited.Task.WaitAsync(Wait));
        Assert.False(await terminated.Task.WaitAsync(Wait));
    }

    [Fact]
    public async Task Run_in_terminal_is_answered_with_the_process_id()
    {
        DapRunInTerminalArguments? asked = null;
        _client.RunInTerminal = arguments =>
        {
            asked = arguments;
            return Task.FromResult(new DapRunInTerminalResult(4242));
        };

        await StartAsync(new JsonObject { ["program"] = "app.py", ["console"] = "integratedTerminal" });
        var answer = await _adapter.Answers["runInTerminal"].Task.WaitAsync(Wait);

        Assert.True(answer.GetProperty("success").GetBoolean());
        Assert.Equal(4242, answer.GetProperty("body").GetProperty("processId").GetInt32());
        Assert.Equal(new[] { "python", "app.py" }, asked!.Args);
        Assert.Equal("C:\\work", asked.Cwd);
        Assert.Equal("1", asked.Env!["A"]);
        Assert.True(_adapter.Received.First().Arguments.GetProperty("supportsRunInTerminalRequest").GetBoolean());
    }

    [Fact]
    public async Task Run_in_terminal_without_a_handler_is_refused()
    {
        await StartAsync(new JsonObject { ["program"] = "app.py", ["console"] = "integratedTerminal" });
        var answer = await _adapter.Answers["runInTerminal"].Task.WaitAsync(Wait);

        Assert.False(answer.GetProperty("success").GetBoolean());
        Assert.Equal("runInTerminal", answer.GetProperty("command").GetString());
    }

    [Fact]
    public async Task An_adapter_that_never_gets_ready_times_out()
    {
        _adapter.SendInitialized = false;
        await _client.InitializeAsync("fake").WaitAsync(Wait);

        var error = await Assert.ThrowsAsync<DapException>(() =>
            _client.StartAsync("launch", new JsonObject(), () => Task.CompletedTask, TimeSpan.FromMilliseconds(300)).WaitAsync(Wait));
        Assert.Equal("launch", error.Command);
        Assert.DoesNotContain("configurationDone", _adapter.Commands);
    }

    [Fact]
    public async Task An_adapter_that_stops_during_launch_fails_the_start()
    {
        _adapter.CrashOnLaunch = true;
        var gone = new TaskCompletionSource();
        _client.AdapterExited += () => gone.TrySetResult();
        await _client.InitializeAsync("fake").WaitAsync(Wait);

        var error = await Assert.ThrowsAsync<DapException>(() =>
            _client.StartAsync("launch", new JsonObject(), () => Task.CompletedTask, Wait).WaitAsync(Wait));
        Assert.True(error.AdapterStopped);
        await gone.Task.WaitAsync(Wait);
        Assert.True(_client.Connection.HasExited);
    }

    [Fact]
    public async Task A_request_after_the_adapter_stopped_fails_at_once()
    {
        _adapter.Dispose();
        var gone = new TaskCompletionSource();
        _client.AdapterExited += () => gone.TrySetResult();
        if (!_client.Connection.HasExited)
        {
            await gone.Task.WaitAsync(Wait);
        }

        var error = await Assert.ThrowsAsync<DapException>(() => _client.ThreadsAsync().WaitAsync(Wait));
        Assert.True(error.AdapterStopped);
    }

    [Fact]
    public async Task An_unknown_command_fails_with_the_adapter_message()
    {
        await _client.InitializeAsync("fake").WaitAsync(Wait);

        var error = await Assert.ThrowsAsync<DapException>(() => _client.PauseAsync(1).WaitAsync(Wait));
        Assert.Equal("unknown command", error.Message);
    }
}
