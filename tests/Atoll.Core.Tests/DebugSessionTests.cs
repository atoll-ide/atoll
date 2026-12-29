using System.Text.Json.Nodes;
using Atoll.Core.Debugging;
using Atoll.Core.Running;

namespace Atoll.Core.Tests;

public class BreakpointStoreTests
{
    private const string File = @"C:\work\app.py";

    [Fact]
    public void Toggle_adds_and_removes_and_keeps_lines_sorted()
    {
        var store = new BreakpointStore();
        var changed = new List<string>();
        store.Changed += changed.Add;

        Assert.True(store.Toggle(File, 9));
        Assert.True(store.Toggle(File, 3));
        Assert.False(store.Toggle(File, 9));

        Assert.Equal(new[] { 3 }, store.For(File).Select(b => b.Line));
        Assert.Equal(3, changed.Count);
        Assert.Equal(new[] { Path.GetFullPath(File) }, store.Files);
    }

    [Fact]
    public void Lines_below_an_edit_move_and_lines_inside_a_deleted_block_join_its_first_line()
    {
        var store = new BreakpointStore();
        foreach (var line in new[] { 2, 5, 6, 10 })
        {
            store.Toggle(File, line);
        }

        store.ShiftLines(File, line: 4, atLineStart: false, removedBreaks: 2, addedBreaks: 0); // lines 5 and 6 joined into 4

        Assert.Equal(new[] { 2, 4, 8 }, store.For(File).Select(b => b.Line));
    }

    [Fact]
    public void Deleting_a_whole_line_keeps_the_breakpoint_of_the_line_that_moves_up_into_it()
    {
        var store = new BreakpointStore();
        store.Toggle(File, 5);
        store.Set(File, new Breakpoint { Line = 6, Condition = "x > 1" });

        store.ShiftLines(File, line: 5, atLineStart: true, removedBreaks: 1, addedBreaks: 0); // line 5 deleted from its start

        Assert.Equal("x > 1", store.For(File).Single(b => b.Line == 5).Condition);
    }

    [Fact]
    public void Replacing_the_whole_text_with_as_many_lines_moves_no_breakpoint()
    {
        var store = new BreakpointStore();
        foreach (var line in new[] { 2, 4, 5 })
        {
            store.Toggle(File, line);
        }

        // Replace All over the whole file: "a" became "b" on lines 1 and 5.
        store.ReplaceLines(File, 1, ["a = 1", "x", "y", "z", "a()"], ["b = 1", "x", "y", "z", "b()"]);

        Assert.Equal(new[] { 2, 4, 5 }, store.For(File).Select(b => b.Line));
    }

    [Fact]
    public void A_reload_that_adds_lines_keeps_each_breakpoint_on_its_text()
    {
        var store = new BreakpointStore();
        foreach (var line in new[] { 11, 13, 15 })
        {
            store.Toggle(File, line);
        }

        // Lines 10…15 became 10…17: a line added after 11 and one after 13, line 10 changed.
        store.ReplaceLines(File, 10, ["v1", "first()", "x", "second()", "y", "third()"],
            ["v2", "first()", "new", "x", "second()", "new", "y", "third()"]);

        Assert.Equal(new[] { 11, 14, 17 }, store.For(File).Select(b => b.Line));
    }

    [Fact]
    public void Enter_at_the_start_of_a_line_pushes_its_breakpoint_down_but_enter_at_its_end_does_not()
    {
        var store = new BreakpointStore();
        store.Toggle(File, 5);

        store.ShiftLines(File, line: 5, atLineStart: true, removedBreaks: 0, addedBreaks: 2);
        Assert.Equal(7, store.For(File).Single().Line);

        store.ShiftLines(File, line: 7, atLineStart: false, removedBreaks: 0, addedBreaks: 1);
        Assert.Equal(7, store.For(File).Single().Line);
    }

    [Fact]
    public void The_debuggers_answer_marks_verified_and_moves_a_breakpoint_to_the_line_it_was_set_on()
    {
        var store = new BreakpointStore();
        store.Toggle(File, 4);
        store.Toggle(File, 99);
        var states = 0;
        store.StatesChanged += _ => states++;

        store.ApplyAnswer(File, new[] { 4, 99 }, new[]
        {
            new DapBreakpoint { Id = 1, Verified = true, Line = 5 },
            new DapBreakpoint { Id = 2, Verified = false, Message = "no code" },
        });

        var list = store.For(File);
        Assert.Equal(5, list[0].Line);
        Assert.Equal(BreakpointState.Verified, list[0].State);
        Assert.Equal(BreakpointState.Unverified, list[1].State);
        Assert.Equal("no code", list[1].Message);
        Assert.Equal(1, states);

        Assert.Equal(Path.GetFullPath(File), store.ApplyEvent(new DapBreakpoint { Id = 2, Verified = true, Line = 99 }));
        Assert.Equal(BreakpointState.Verified, store.At(File, 99)!.State);

        store.ForgetStates();
        Assert.All(store.For(File), b => Assert.Equal(BreakpointState.Unknown, b.State));
    }

    [Fact]
    public void A_message_that_is_a_translation_key_is_not_shown()
    {
        var store = new BreakpointStore();
        store.Toggle(File, 4);

        store.ApplyAnswer(File, new[] { 4 }, new[] { new DapBreakpoint { Id = 1, Verified = false, Message = "breakpoint.provisionalBreakpoint" } });

        Assert.Equal(BreakpointState.Unverified, store.At(File, 4)!.State);
        Assert.Null(store.At(File, 4)!.Message);
    }

    [Fact]
    public void A_breakpoint_the_program_stopped_on_is_bound()
    {
        var store = new BreakpointStore();
        store.Toggle(File, 4);
        store.Toggle(File, 9);
        store.ApplyAnswer(File, new[] { 4, 9 }, new[]
        {
            new DapBreakpoint { Id = 1, Verified = false, Message = "not bound yet" },
            new DapBreakpoint { Id = 2, Verified = false },
        });

        store.MarkHit(new[] { 1 });

        Assert.Equal(BreakpointState.Verified, store.At(File, 4)!.State);
        Assert.Null(store.At(File, 4)!.Message);
        Assert.Equal(BreakpointState.Unverified, store.At(File, 9)!.State);
    }

    [Fact]
    public void Saved_breakpoints_load_back_without_bad_lines_or_repeats()
    {
        var store = new BreakpointStore();
        store.Set(File, new Breakpoint { Line = 3, Condition = "x > 1", Enabled = false });
        var json = System.Text.Json.JsonSerializer.Serialize(store.Snapshot());

        var saved = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, List<Breakpoint>>>(json)!;
        saved[File].Add(new Breakpoint { Line = 3 });
        saved[File].Add(new Breakpoint { Line = 0 });
        var other = new BreakpointStore();
        other.Load(saved);

        var only = Assert.Single(other.For(File));
        Assert.Equal("x > 1", only.Condition);
        Assert.False(only.Enabled);
    }
}

public class DebugLaunchTests
{
    [Fact]
    public void Placeholders_are_filled_in_every_string_however_deep()
    {
        var configuration = JsonNode.Parse("""
            { "type": "debugpy", "request": "launch", "program": "${file}", "cwd": "${fileDirname}",
              "args": ["--root", "${workspaceFolder}"], "env": { "X": "${fileBasenameNoExtension}" }, "justMyCode": true, "port": 5678 }
            """)!.AsObject();

        var expanded = DebugLaunch.Expand(configuration, new RunContext(@"C:\work\app.py", @"C:\work"));

        Assert.Equal(@"C:\work\app.py", (string?)expanded["program"]);
        Assert.Equal(@"C:\work", (string?)expanded["cwd"]);
        Assert.Equal(@"C:\work", (string?)expanded["args"]![1]);
        Assert.Equal("app", (string?)expanded["env"]!["X"]);
        Assert.True((bool)expanded["justMyCode"]!);
        Assert.Equal(5678, (int)expanded["port"]!);
        Assert.Equal("${file}", (string?)configuration["program"]); // the original is not changed
        Assert.Equal("launch", DebugLaunch.RequestOf(expanded));
    }

    [Fact]
    public void An_adapter_on_node_is_known_by_its_command_or_arguments()
    {
        Assert.True(DebugLaunch.RunsOnNode(new DebuggerContribution { Command = "${node}", Args = { "a.js" } }));
        Assert.True(DebugLaunch.RunsOnNode(new DebuggerContribution { Command = "cmd", Args = { "/c", "${node}" } }));
        Assert.False(DebugLaunch.RunsOnNode(new DebuggerContribution { Command = "${toolDir:netcoredbg}/netcoredbg.exe" }));
    }

    [Fact]
    public void Only_a_tool_named_by_its_folder_must_be_the_ides_copy()
    {
        var debugger = new DebuggerContribution
        {
            Command = "${toolDir:netcoredbg}/netcoredbg.exe",
            Tools = { "netcoredbg", "dotnet" },
            Prepare = { new DebugPrepareStep { Command = "dotnet", Args = { "build" } } },
        };

        Assert.True(DebugLaunch.NeedsToolFolder(debugger, "netcoredbg"));
        Assert.False(DebugLaunch.NeedsToolFolder(debugger, "dotnet"));
        Assert.True(DebugLaunch.NeedsToolFolder(new DebuggerContribution { Env = { ["PYTHONPATH"] = "${toolDir:debugpy}" } }, "debugpy"));
    }

    [Fact]
    public void A_program_is_found_in_the_folders_of_path()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"atoll-path-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "node.exe"), "x");
            var path = string.Join(Path.PathSeparator, "", "\"broken\0\"", Path.Combine(dir, "missing"), dir);
            Assert.Equal(Path.Combine(dir, "node.exe"), DebugLaunch.FindOnPath("node.exe", path));
            Assert.Null(DebugLaunch.FindOnPath("node.exe", Path.Combine(dir, "missing")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Placeholders_the_ide_does_not_know_are_left_for_the_adapter_in_a_debug_configuration_only()
    {
        var configuration = new JsonObject { ["program"] = "${file}", ["env"] = new JsonObject { ["XDEBUG_CONFIG"] = "client_port=${port}" } };

        var expanded = DebugLaunch.Expand(configuration, new RunContext(@"C:\work\a.php", @"C:\work"));

        Assert.Equal(@"C:\work\a.php", (string?)expanded["program"]);
        Assert.Equal("client_port=${port}", (string?)expanded["env"]!["XDEBUG_CONFIG"]);
        Assert.Throws<RunException>(() => RunVariables.Expand("${port}", new RunContext(null, @"C:\work"))); // a run command: an error
    }

    [Fact]
    public void A_check_runs_the_configurations_program_with_its_arguments()
    {
        var check = new DebugCheck
        {
            When = "program", Command = "${config:runtimeExecutable:php}", Args = ["${config:runtimeArgs}", "-m"], Expect = "Xdebug",
        };

        Assert.False(check.AppliesTo(new JsonObject { ["port"] = 9003 })); // listening for a site: nothing to check
        var (bare, bareArguments) = check.CommandFor(new JsonObject { ["program"] = "a.php" });
        Assert.Equal("php", bare);
        Assert.Equal(["-m"], bareArguments);
        var (program, arguments) = check.CommandFor(new JsonObject
        {
            ["program"] = "a.php", ["runtimeExecutable"] = @"C:\xampp\php\php.exe",
            ["runtimeArgs"] = new JsonArray("-dxdebug.start_with_request=yes", "-dzend_extension=xdebug"),
        });
        Assert.Equal(@"C:\xampp\php\php.exe", program);
        Assert.Equal(["-dxdebug.start_with_request=yes", "-dzend_extension=xdebug", "-m"], arguments);
    }

    [Fact]
    public async Task A_check_fails_with_its_message_when_the_output_lacks_the_text()
    {
        var found = new DebugCheck { Command = "cmd", Args = ["/c", "echo", "[Zend Modules] Xdebug"], Expect = "xdebug", Message = "no" };
        var missing = new DebugCheck { Command = "cmd", Args = ["/c", "echo", "[PHP Modules] Core"], Expect = "Xdebug", Message = "this PHP has no Xdebug" };
        var configuration = new JsonObject { ["program"] = "a.php" };

        Assert.Null(await DebugCheck.FirstFailureAsync([found], configuration, Path.GetTempPath()));
        Assert.Equal("this PHP has no Xdebug", await DebugCheck.FirstFailureAsync([found, missing], configuration, Path.GetTempPath()));
        Assert.Contains("this PHP has no Xdebug", await DebugCheck.FirstFailureAsync(
            [new DebugCheck { Command = "no-such-php-here", Expect = "Xdebug", Message = "this PHP has no Xdebug" }], configuration, Path.GetTempPath()));
        Assert.Contains("no program", await DebugCheck.FirstFailureAsync(
            [new DebugCheck { Command = "${config:runtimeExecutable}", Expect = "Xdebug", Message = "no program" }], configuration, Path.GetTempPath()));
    }

    [Fact]
    public async Task A_check_runs_with_the_variables_of_the_configuration()
    {
        var check = new DebugCheck { Command = "cmd", Args = ["/c", "echo", "%ATOLL_CHECK_MODULE%"], Expect = "Xdebug", Message = "no" };
        var configuration = new JsonObject { ["program"] = "a.php", ["env"] = new JsonObject { ["ATOLL_CHECK_MODULE"] = "Xdebug" } };

        Assert.Null(await DebugCheck.FirstFailureAsync([check], configuration, Path.GetTempPath()));
    }

    [Fact]
    public void A_bad_request_or_a_missing_tool_is_an_error_for_the_user()
    {
        Assert.Throws<RunException>(() => DebugLaunch.RequestOf(new JsonObject { ["request"] = "run" }));

        var debugger = new DebuggerContribution { Type = "debugpy", Command = "${toolDir:python}/python.exe", PluginFolder = @"C:\plugins\lang-python" };
        Assert.Throws<RunException>(() => DebugLaunch.AdapterCommand(debugger, _ => null));
    }

    [Fact]
    public void A_server_adapter_gets_its_port_and_the_ides_node()
    {
        var debugger = new DebuggerContribution
        {
            Type = "pwa-node", Server = true, Command = "${node}",
            Args = ["${toolDir:js-debug}/js-debug/src/dapDebugServer.js", "${port}", "127.0.0.1"],
        };

        var command = DebugLaunch.AdapterCommand(debugger, id => id == "js-debug" ? @"C:\tools\js-debug@1" : null,
            new Dictionary<string, string> { ["port"] = "51234", ["node"] = @"C:\runtime\node\node.exe" });

        Assert.Equal(@"C:\runtime\node\node.exe", command.Program);
        Assert.Equal([@"C:\tools\js-debug@1/js-debug/src/dapDebugServer.js", "51234", "127.0.0.1"], command.Arguments);
    }

    [Fact]
    public async Task A_server_adapter_is_connected_to_once_it_listens()
    {
        var port = DapConnection.FreePort();
        // A "server" that starts listening a moment later, like node loading js-debug.
        var script = $"Start-Sleep -Milliseconds 500; $l = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, {port}); $l.Start(); $c = $l.AcceptTcpClient(); Start-Sleep -Seconds 30";
        using var connection = await DapConnection.StartServerAsync("powershell", ["-NoProfile", "-Command", script], Path.GetTempPath(), null, port, TimeSpan.FromSeconds(20));

        Assert.False(connection.HasExited);
        Assert.NotNull(connection.ProcessId);
    }

    [Fact]
    public async Task A_server_adapter_that_never_listens_is_an_error_with_its_output()
    {
        var port = DapConnection.FreePort();
        var error = await Assert.ThrowsAsync<TimeoutException>(() => DapConnection.StartServerAsync("cmd", ["/c", "echo", "no-node-here"],
            Path.GetTempPath(), null, port, TimeSpan.FromSeconds(10)));

        Assert.Contains("no-node-here", error.Message);
    }

    [Fact]
    public void The_adapter_command_gets_the_plugin_and_tool_folders()
    {
        var debugger = new DebuggerContribution
        {
            Type = "debugpy",
            Command = "${toolDir:python}/python.exe",
            Args = { "-m", "debugpy.adapter" },
            Env = { ["PYTHONPATH"] = "${pluginDir}/debugpy" },
            PluginFolder = @"C:\plugins\lang-python",
        };

        var command = DebugLaunch.AdapterCommand(debugger, id => id == "python" ? @"C:\tools\python@3.15" : null);

        Assert.Equal(@"C:\tools\python@3.15\python.exe", command.Program);
        Assert.Equal(new[] { "-m", "debugpy.adapter" }, command.Arguments);
        Assert.Equal(@"C:\plugins\lang-python/debugpy", command.Environment["PYTHONPATH"]);
    }

    [Fact]
    public void The_file_configuration_is_a_copy_of_the_first_launch_one()
    {
        var debugger = new DebuggerContribution
        {
            InitialConfigurations =
            {
                new JsonObject { ["request"] = "attach", ["name"] = "Attach" },
                new JsonObject { ["request"] = "launch", ["name"] = "File", ["program"] = "${file}" },
            },
        };

        var configuration = debugger.FileConfiguration()!;
        configuration["program"] = "changed";

        Assert.Equal("File", (string?)configuration["name"]);
        Assert.Equal("${file}", (string?)debugger.InitialConfigurations[1]["program"]);
    }
}

public sealed class DebugSessionTests : IAsyncDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private const string File = @"C:\work\app.py";

    private readonly DapClient _client;
    private readonly FakeAdapter _adapter;
    private readonly BreakpointStore _breakpoints = new();
    private readonly DebugSession _session;

    public DebugSessionTests()
    {
        var (adapterIn, toAdapter) = TestPipe.Create();
        var (clientIn, toClient) = TestPipe.Create();
        _client = new DapClient(new DapConnection(clientIn, toAdapter));
        _adapter = new FakeAdapter(adapterIn, toClient);
        _session = new DebugSession(_client, _breakpoints, "app.py");
    }

    public async ValueTask DisposeAsync()
    {
        await _session.DisposeAsync();
        _adapter.Dispose();
    }

    private async Task WaitForAsync(Func<bool> condition)
    {
        var done = new TaskCompletionSource();
        void Check()
        {
            if (condition())
            {
                done.TrySetResult();
            }
        }

        _session.Changed += Check;
        Check();
        await done.Task.WaitAsync(Wait);
        _session.Changed -= Check;
    }

    [Fact]
    public void A_stop_inside_the_runtime_shows_the_first_frame_with_a_file()
    {
        var file = Path.GetTempFileName();
        try
        {
            var runtime = new DapStackFrame { Name = "__cxa_throw", Source = new DapSource { Path = "throw.exe`__cxa_throw" }, Line = 1 };
            var parse = new DapStackFrame { Name = "parse(int)", Source = new DapSource { Path = file }, Line = 6 };
            Assert.Same(parse, DebugSession.FrameToShow([runtime, parse]));
            Assert.Same(runtime, DebugSession.FrameToShow([new DapStackFrame { Name = "no source" }, runtime]));
            Assert.Null(DebugSession.FrameToShow([]));
        }
        finally
        {
            System.IO.File.Delete(file);
        }
    }

    [Fact]
    public async Task Exception_filters_take_the_plugins_labels()
    {
        var (adapterIn, toAdapter) = TestPipe.Create();
        var (clientIn, toClient) = TestPipe.Create();
        using var adapter = new FakeAdapter(adapterIn, toClient);
        await using var session = new DebugSession(new DapClient(new DapConnection(clientIn, toAdapter)), new BreakpointStore(), "app")
        {
            ExceptionFilterLabels = new Dictionary<string, string> { ["raised"] = "Every Raise" },
        };

        await session.StartAsync("fake", "launch", new JsonObject { ["program"] = File }, Wait).WaitAsync(Wait);

        Assert.Equal(new[] { "Every Raise", "Uncaught Exceptions" }, session.OfferedExceptionFilters.Select(f => f.Label));
        Assert.True(session.OfferedExceptionFilters.Single(f => f.Filter == "uncaught").Default);
    }

    [Fact]
    public async Task A_stop_on_an_exception_asks_what_was_thrown()
    {
        _adapter.StopReason = "exception";

        await _session.StartAsync("fake", "launch", new JsonObject { ["program"] = File }, Wait).WaitAsync(Wait);
        await WaitForAsync(() => _session.State == DebugState.Stopped && _session.CurrentFrame is not null);

        Assert.Equal("exception", _session.StopEvent?.Reason);
        Assert.Equal("Error: cannot parse bad", _session.ExceptionText);
    }

    [Theory]
    [InlineData("TypeError", "x is not a function\n at f", null, "TypeError: x is not a function")]
    [InlineData("Error", "Error: boom", null, "Error: boom")]
    [InlineData("", null, "message only", "message only")]
    [InlineData("ValueError", null, null, "ValueError")]
    public void An_exception_is_one_line_with_its_name(string id, string? description, string? message, string expected) =>
        Assert.Equal(expected, new DapExceptionInfo { ExceptionId = id, Description = description, Details = new DapExceptionDetails { Message = message } }.Summary());

    [Fact]
    public async Task Start_sends_the_stored_breakpoints_and_default_exception_filters_then_stops_with_frames()
    {
        _breakpoints.Toggle(File, 4);

        await _session.StartAsync("fake", "launch", new JsonObject { ["program"] = File }, Wait).WaitAsync(Wait);
        await WaitForAsync(() => _session.State == DebugState.Stopped && _session.CurrentFrame is not null);

        Assert.Equal(new[] { "initialize", "launch", "setBreakpoints", "setExceptionBreakpoints", "configurationDone" },
            _adapter.Commands.Take(5));
        var filters = _adapter.Received.Single(r => r.Command == "setExceptionBreakpoints").Arguments.GetProperty("filters");
        Assert.Equal(new[] { "uncaught" }, filters.EnumerateArray().Select(f => f.GetString()));

        Assert.Equal("breakpoint", _session.StopEvent?.Reason);
        Assert.Equal(1, _session.ThreadId);
        Assert.Equal(5, _session.CurrentFrame!.Line);
        Assert.Equal(2, _session.Frames.Count);

        // The debugger set the breakpoint one line lower (line 5): the store follows it.
        var stored = Assert.Single(_breakpoints.For(File));
        Assert.Equal(5, stored.Line);
        Assert.Equal(BreakpointState.Verified, stored.State);
    }

    [Fact]
    public async Task A_child_session_the_adapter_asks_for_gets_the_breakpoints_and_its_stop_is_shown()
    {
        // As js-debug: the root starts the program, the program is debugged in a child session over a second connection.
        var (rootIn, toRoot) = TestPipe.Create();
        var (clientIn, toClient) = TestPipe.Create();
        using var root = new FakeAdapter(rootIn, toClient) { StopAfterConfiguration = false };
        var (childIn, toChild) = TestPipe.Create();
        var (childClientIn, toChildClient) = TestPipe.Create();
        using var child = new FakeAdapter(childIn, toChildClient);
        var connected = 0;
        var store = new BreakpointStore();
        store.Toggle(File, 4);
        await using var session = new DebugSession(new DapClient(new DapConnection(clientIn, toRoot)), store, "app.js",
            _ => Interlocked.Increment(ref connected) == 1
                ? Task.FromResult(new DapConnection(childClientIn, toChild))
                : throw new IOException("only one child here"));

        await session.StartAsync("fake", "launch", new JsonObject { ["program"] = File }, Wait).WaitAsync(Wait);
        var stopped = new TaskCompletionSource();
        session.Changed += () =>
        {
            if (session.State == DebugState.Stopped && session.CurrentFrame is not null)
            {
                stopped.TrySetResult();
            }
        };
        await root.RequestAsync("startDebugging", new { request = "launch", configuration = new { type = "fake", name = "app.js [1]", __pendingTargetId = "t1" } });
        await stopped.Task.WaitAsync(Wait);

        Assert.True((await root.Answers["startDebugging"].Task.WaitAsync(Wait)).GetProperty("success").GetBoolean());
        var launch = child.Received.Single(r => r.Command == "launch").Arguments;
        Assert.Equal("t1", launch.GetProperty("__pendingTargetId").GetString());
        Assert.Contains("setBreakpoints", child.Commands);
        Assert.NotSame(session.RootClient, session.Client); // variables and steps go to the child

        // A breakpoint changed now goes to the child only.
        var rootSets = root.Commands.Count(c => c == "setBreakpoints");
        store.Toggle(File, 7);
        await WaitUntilAsync(() => child.Commands.Count(c => c == "setBreakpoints") == 2);
        Assert.Equal(rootSets, root.Commands.Count(c => c == "setBreakpoints"));

        // Continue goes to the child; it ends, the session goes on until the root ends.
        await session.ContinueAsync();
        await WaitUntilAsync(() => ReferenceEquals(session.Client, session.RootClient));
        Assert.Contains("continue", child.Commands);
        Assert.DoesNotContain("continue", root.Commands);
        Assert.NotEqual(DebugState.Ended, session.State);

        await root.EventAsync("terminated", null);
        await session.Ended.WaitAsync(Wait);
    }

    [Fact]
    public async Task Of_two_processes_stopped_at_once_the_second_waits_its_turn_and_steps_go_to_the_one_shown()
    {
        // "npm run dev" with workers: every process is a child session of its own.
        var (rootIn, toRoot) = TestPipe.Create();
        var (clientIn, toClient) = TestPipe.Create();
        using var root = new FakeAdapter(rootIn, toClient) { StopAfterConfiguration = false };
        var adapters = new List<FakeAdapter>();
        var connections = new Queue<DapConnection>();
        foreach (var stops in new[] { true, true, false })
        {
            var (childIn, toChild) = TestPipe.Create();
            var (childClientIn, toChildClient) = TestPipe.Create();
            adapters.Add(new FakeAdapter(childIn, toChildClient) { StopAfterConfiguration = stops });
            connections.Enqueue(new DapConnection(childClientIn, toChild));
        }

        var store = new BreakpointStore();
        store.Toggle(File, 4);
        await using var session = new DebugSession(new DapClient(new DapConnection(clientIn, toRoot)), store, "npm: dev",
            _ => Task.FromResult(connections.Dequeue()));
        await session.StartAsync("fake", "launch", new JsonObject(), Wait).WaitAsync(Wait);
        Task Child() => root.RequestAsync("startDebugging", new { request = "launch", configuration = new { type = "fake", name = "p" } });

        await Child();
        await WaitUntilAsync(() => session.State == DebugState.Stopped && session.CurrentFrame is not null);
        var first = session.Client;
        await Child(); // stops as well
        await Child(); // only runs
        await WaitUntilAsync(() => adapters[2].Commands.Contains("configurationDone") && adapters[1].Commands.Contains("configurationDone"));
        await Task.Delay(200);
        Assert.Same(first, session.Client);
        Assert.Equal(DebugState.Stopped, session.State);

        await session.ContinueAsync();
        await WaitUntilAsync(() => session.State == DebugState.Stopped && session.CurrentFrame is not null && !ReferenceEquals(session.Client, first));
        Assert.Contains("continue", adapters[0].Commands);
        Assert.DoesNotContain("continue", adapters[1].Commands);

        await session.ContinueAsync();
        await WaitUntilAsync(() => adapters[1].Commands.Contains("continue"));
        Assert.DoesNotContain("continue", adapters[2].Commands);
        adapters.ForEach(a => a.Dispose());
    }

    [Fact]
    public void A_breakpoint_set_in_one_process_is_set_whatever_the_others_say()
    {
        object npm = new(), program = new();
        var store = new BreakpointStore();
        store.Toggle(File, 4);
        store.Toggle(File, 9);
        DapBreakpoint Said(int id, bool verified) => new() { Id = id, Verified = verified };

        store.ApplyAnswer(File, [4, 9], [Said(1, true), Said(2, false)], program);
        store.ApplyAnswer(File, [4, 9], [Said(2, false), Said(1, false)], npm); // the same ids, other breakpoints
        Assert.Equal([BreakpointState.Verified, BreakpointState.Unverified], store.For(File).Select(b => b.State));

        store.MarkHit([2], program);
        Assert.Equal([BreakpointState.Verified, BreakpointState.Verified], store.For(File).Select(b => b.State));

        store.ForgetSource(program); // the process ended
        Assert.Equal([BreakpointState.Unverified, BreakpointState.Unverified], store.For(File).Select(b => b.State));
        store.ForgetSource(npm);
        Assert.Equal([BreakpointState.Unknown, BreakpointState.Unknown], store.For(File).Select(b => b.State));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task A_terminated_session_ends_soon_even_if_disconnect_is_not_answered()
    {
        _adapter.IgnoreDisconnect = true;
        await _session.StartAsync("fake", "launch", new JsonObject(), Wait).WaitAsync(Wait);

        await _adapter.EventAsync("terminated", null);
        await _session.Ended.WaitAsync(TimeSpan.FromSeconds(2.5)); // less than the 3 s a stop by the user waits
    }

    [Fact]
    public async Task Hidden_exception_filters_are_neither_offered_nor_set()
    {
        var (adapterIn, toAdapter) = TestPipe.Create();
        var (clientIn, toClient) = TestPipe.Create();
        using var adapter = new FakeAdapter(adapterIn, toClient);
        await using var session = new DebugSession(new DapClient(new DapConnection(clientIn, toAdapter)), new BreakpointStore(), "app")
        {
            HiddenExceptionFilters = ["uncaught"],
        };

        await session.StartAsync("fake", "launch", new JsonObject { ["program"] = File }, Wait, ["raised", "uncaught"]).WaitAsync(Wait);

        Assert.Equal(["raised"], session.OfferedExceptionFilters.Select(f => f.Filter));
        Assert.Equal(["raised"], session.ExceptionFilters);
        var filters = adapter.Received.Single(r => r.Command == "setExceptionBreakpoints").Arguments.GetProperty("filters");
        Assert.Equal(["raised"], filters.EnumerateArray().Select(f => f.GetString()));
    }

    [Fact]
    public async Task A_breakpoint_toggled_during_the_session_is_sent_at_once()
    {
        await _session.StartAsync("fake", "launch", new JsonObject(), Wait).WaitAsync(Wait);
        Assert.DoesNotContain("setBreakpoints", _adapter.Commands); // no breakpoints at start: nothing to send

        var states = new TaskCompletionSource();
        _breakpoints.StatesChanged += _ => states.TrySetResult();
        _breakpoints.Toggle(File, 7);
        await states.Task.WaitAsync(Wait);

        var sent = _adapter.Received.Single(r => r.Command == "setBreakpoints").Arguments;
        Assert.Equal(7, sent.GetProperty("breakpoints")[0].GetProperty("line").GetInt32());
        Assert.Equal(BreakpointState.Verified, _breakpoints.At(File, 7)!.State);
    }

    [Fact]
    public async Task Selecting_a_frame_changes_the_current_one()
    {
        await _session.StartAsync("fake", "launch", new JsonObject(), Wait).WaitAsync(Wait);
        await WaitForAsync(() => _session.Frames.Count == 2);

        _session.SelectFrame(_session.Frames[1]);

        Assert.Equal("<module>", _session.CurrentFrame!.Name);
    }

    [Fact]
    public async Task Continue_runs_and_the_program_ending_ends_the_session_and_forgets_the_states()
    {
        _breakpoints.Toggle(File, 4);
        var output = new TaskCompletionSource<string>();
        _session.Output += e => output.TrySetResult(e.Output);
        await _session.StartAsync("fake", "launch", new JsonObject(), Wait).WaitAsync(Wait);
        await WaitForAsync(() => _session.State == DebugState.Stopped && _session.CurrentFrame is not null);

        await _session.ContinueAsync().WaitAsync(Wait);
        await _session.Ended.WaitAsync(Wait);

        Assert.Equal(DebugState.Ended, _session.State);
        Assert.Equal(3, _session.ExitCode);
        Assert.Equal("привет\n", await output.Task.WaitAsync(Wait));
        Assert.Contains("disconnect", _adapter.Commands);
        Assert.True(_adapter.Received.Single(r => r.Command == "disconnect").Arguments.GetProperty("terminateDebuggee").GetBoolean());
        Assert.Equal(BreakpointState.Unknown, _breakpoints.For(File).Single().State);
        Assert.Empty(_session.Frames);
    }

    [Fact]
    public async Task Stop_disconnects_and_leaves_an_attached_program_running()
    {
        await _session.StartAsync("fake", "attach", new JsonObject(), Wait).WaitAsync(Wait);

        await _session.StopAsync().WaitAsync(Wait);

        Assert.Equal(DebugState.Ended, _session.State);
        Assert.False(_adapter.Received.Single(r => r.Command == "disconnect").Arguments.GetProperty("terminateDebuggee").GetBoolean());
    }
}

public class DebugHoverTests
{
    [Theory]
    [InlineData("    s += x", 9, "x")]
    [InlineData("    s += x", 4, "s")]
    [InlineData("print(self.items[0])", 12, "self.items")]
    [InlineData("print(self.items[0])", 7, "self")]
    [InlineData("echo $post->ID;", 13, "$post->ID")]
    [InlineData("echo $post->ID;", 7, "$post")]
    [InlineData("std::cout << value;", 14, "value")]
    [InlineData("auto n = Foo::count;", 15, "Foo::count")]
    public void The_name_under_the_pointer_with_the_members_before_it(string line, int column, string expected)
    {
        Assert.Equal(expected, DebugHover.ExpressionAt(line, column)?.Expression);
    }

    [Theory]
    [InlineData("    s += x", 6)] // an operator
    [InlineData("    s += 42", 9)] // a number
    [InlineData("for x in items:", 1)] // a keyword
    [InlineData("x", 5)] // past the end
    public void Nothing_to_evaluate(string line, int column)
    {
        Assert.Null(DebugHover.ExpressionAt(line, column));
    }

    [Fact]
    public void A_call_after_the_name_is_not_taken()
    {
        var hover = DebugHover.ExpressionAt("result = total(numbers)", 11)!.Value;
        Assert.Equal("total", hover.Expression);
        Assert.Equal((9, 14), (hover.Start, hover.End));
    }
}

public class LaunchFileTests
{
    [Fact]
    public void Reads_VS_Code_launch_json_with_comments_and_trailing_commas()
    {
        var configurations = LaunchFile.Parse("""
            // from the docs
            {
              "version": "0.2.0",
              "configurations": [
                { "name": "Run app", "type": "debugpy", "request": "launch", "program": "${workspaceFolder}/app.py", "args": ["--fast"], },
                { "name": "Attach", "type": "debugpy", "request": "attach", "connect": { "host": "localhost", "port": 5678 } },
              ],
            }
            """);

        Assert.Equal(["Run app", "Attach"], configurations.Select(c => c.Name));
        Assert.False(configurations[0].IsAttach);
        Assert.True(configurations[1].IsAttach);
        Assert.Equal("--fast", (string?)configurations[0].Body["args"]![0]);
        Assert.Equal(5678, (int)configurations[1].Body["connect"]!["port"]!);
    }

    [Fact]
    public void Skips_entries_without_name_type_or_a_known_request_and_repeated_names()
    {
        var configurations = LaunchFile.Parse("""
            { "configurations": [
              { "type": "debugpy", "request": "launch" },
              { "name": "No type", "request": "launch" },
              { "name": "Odd", "type": "debugpy", "request": "run" },
              { "name": "Good", "type": "debugpy", "request": "launch" },
              { "name": "good", "type": "node", "request": "launch" },
              "not an object"
            ] }
            """);

        Assert.Equal("Good", Assert.Single(configurations).Name);
    }

    [Fact]
    public void Broken_json_says_where()
    {
        var error = Assert.Throws<RunException>(() => LaunchFile.Parse("{\n  \"configurations\": [\n    { \"name\": }\n  ]\n}"));
        Assert.Contains(".ide/launch.json", error.Message);
        Assert.Contains("3", error.Message);
    }

    [Fact]
    public void No_configurations_is_an_empty_list()
    {
        Assert.Empty(LaunchFile.Parse("{}"));
        Assert.Empty(LaunchFile.Parse("[]"));
    }

    [Fact]
    public void The_template_has_the_debuggers_starting_configurations_and_reads_back()
    {
        var python = new DebuggerContribution
        {
            Type = "debugpy",
            Languages = ["python"],
            Command = "python",
            InitialConfigurations = [new JsonObject { ["name"] = "Python: Current File", ["type"] = "debugpy", ["request"] = "launch", ["program"] = "${file}" }],
        };
        var node = new DebuggerContribution
        {
            Type = "node",
            Label = "Node",
            Languages = ["javascript"],
            Command = "node",
            InitialConfigurations = [new JsonObject { ["request"] = "attach", ["port"] = 9229 }],
        };

        var text = LaunchFile.Template([node, python], "python");
        var configurations = LaunchFile.Parse(text);

        Assert.StartsWith("//", text);
        Assert.Equal(["Python: Current File", "Node: attach"], configurations.Select(c => c.Name)); // the current language first
        Assert.Equal("node", configurations[1].Type);
        Assert.Contains("${file}", text);
    }

    [Fact]
    public void A_debugger_answers_to_its_aliases()
    {
        var debugger = new DebuggerContribution { Type = "debugpy", Aliases = ["python"], Command = "python" };
        Assert.True(debugger.IsOfType("debugpy"));
        Assert.True(debugger.IsOfType("Python"));
        Assert.False(debugger.IsOfType("node"));
    }
}

public class AttachTests
{
    [Fact]
    public void The_address_of_an_attach_configuration()
    {
        Assert.Equal(("localhost", 5678), DebugLaunch.AttachAddress(new JsonObject { ["request"] = "attach", ["connect"] = new JsonObject { ["port"] = 5678 } }));
        Assert.Equal(("10.0.0.2", 5679), DebugLaunch.AttachAddress(new JsonObject { ["request"] = "attach", ["host"] = "10.0.0.2", ["port"] = "5679" }));
        Assert.Null(DebugLaunch.AttachAddress(new JsonObject { ["request"] = "attach", ["processId"] = 42 }));
        Assert.Null(DebugLaunch.AttachAddress(new JsonObject { ["request"] = "launch", ["port"] = 5678 }));
        Assert.Null(DebugLaunch.AttachAddress(new JsonObject { ["request"] = "attach", ["port"] = 70000 }));
    }

    [Fact]
    public async Task Talks_to_an_adapter_listening_on_a_port()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var accepted = listener.AcceptTcpClientAsync();

        using var connection = await DapConnection.ConnectAsync("127.0.0.1", port, TimeSpan.FromSeconds(5));
        using var server = await accepted;
        using var adapter = new FakeAdapter(server.GetStream(), server.GetStream());
        var client = new DapClient(connection);

        await client.InitializeAsync("debugpy", "en");

        Assert.Contains("initialize", adapter.Commands);
    }

    [Fact]
    public async Task Nobody_listening_says_so()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop(); // the port is free now: the connection is refused

        var error = await Assert.ThrowsAsync<IOException>(() => DapConnection.ConnectAsync("127.0.0.1", port, TimeSpan.FromSeconds(5)));
        Assert.Contains(port.ToString(), error.Message);
    }
}

public class DebugPrepareTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("atoll-prepare-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static RunCommand Cmd(params string[] args) => new() { Command = "cmd", Args = ["/c", .. args] };

    [Fact]
    public async Task The_last_line_of_the_last_step_is_the_program_and_all_output_is_shown()
    {
        var shown = new List<string>();
        var program = await DebugPrepare.RunAsync([Cmd("echo", "building"), Cmd("echo", "C:\\out\\app.dll")],
            new RunContext(null, _root), _root, line => { lock (shown) { shown.Add(line); } });

        Assert.Equal("C:\\out\\app.dll", program);
        Assert.Contains(shown, l => l.Contains("building"));
        Assert.Contains(shown, l => l.StartsWith("> cmd"));
    }

    [Fact]
    public async Task A_failing_step_stops_the_rest()
    {
        var shown = new List<string>();
        var error = await Assert.ThrowsAsync<RunException>(() => DebugPrepare.RunAsync([Cmd("exit", "3"), Cmd("echo", "never")],
            new RunContext(null, _root), _root, line => { lock (shown) { shown.Add(line); } }));

        Assert.Contains("3", error.Message);
        Assert.DoesNotContain(shown, l => l == "never");
    }

    [Fact]
    public async Task Steps_for_another_language_are_skipped_and_the_named_program_is_prepared()
    {
        var file = Path.Combine(_root, "hello.c");
        var debugger = new DebuggerContribution
        {
            Prepare =
            [
                new DebugPrepareStep { Languages = ["cpp"], Command = "cmd", Args = ["/c", "echo", "cpp-build"] },
                new DebugPrepareStep { Languages = ["c"], Command = "cmd", Args = ["/c", "echo", "c-build"] },
            ],
            PreparedProgram = "${fileDirname}\\${fileBasenameNoExtension}.exe",
        };
        var shown = new List<string>();

        var program = await DebugPrepare.RunAsync(debugger, "c", new RunContext(file, _root), _root, line => { lock (shown) { shown.Add(line); } });

        Assert.Equal(Path.Combine(_root, "hello.exe"), program);
        Assert.Contains(shown, l => l.Trim() == "c-build");
        Assert.DoesNotContain(shown, l => l.Contains("cpp-build"));
    }

    [Fact]
    public void Only_a_configuration_naming_prepared_needs_it()
    {
        Assert.True(DebugPrepare.IsNeeded(new JsonObject { ["program"] = "${prepared}" }));
        Assert.False(DebugPrepare.IsNeeded(new JsonObject { ["program"] = "${file}" }));
    }

    [Fact]
    public void Nearest_finds_the_project_above_the_file_or_falls_back_to_the_file()
    {
        var project = Path.Combine(_root, "app", "app.csproj");
        var file = Path.Combine(_root, "app", "src", "Program.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(project, "<Project />");
        File.WriteAllText(file, "");
        var loose = Path.Combine(_root, "tools", "script.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(loose)!);
        File.WriteAllText(loose, "");

        Assert.Equal(project, RunVariables.Expand("${nearest:*.csproj}", new RunContext(file, _root)));
        Assert.Equal(loose, RunVariables.Expand("${nearest:*.csproj}", new RunContext(loose, _root)));
        Assert.Equal("C:\\b\\x.dll", RunVariables.Expand("${prepared}", new RunContext(null, _root) { Prepared = "C:\\b\\x.dll" }));
        Assert.Throws<RunException>(() => RunVariables.Expand("${prepared}", new RunContext(null, _root)));
    }

    private static DebuggerContribution Browser(string type = "pwa-chrome", params string[] preferredIf) => new()
    {
        Type = type, Command = "node", Languages = { "html" }, BreakpointLanguages = { "typescriptreact" },
        PreferredIf = preferredIf.ToList(),
        Defaults = new JsonObject { ["userDataDir"] = "${dataDir}", ["webRoot"] = "${workspaceFolder}" },
    };

    [Fact]
    public void Defaults_fill_only_what_the_configuration_lacks()
    {
        var page = new JsonObject { ["request"] = "launch", ["file"] = "${file}" };
        Assert.True(DebugLaunch.NeedsDataFolder(Browser(), page));
        DebugLaunch.ApplyDefaults(Browser(), page, @"C:\site", @"C:\data\chrome");
        Assert.Equal(@"C:\data\chrome", (string?)page["userDataDir"]);
        Assert.Equal("${workspaceFolder}", (string?)page["webRoot"]); // expanded with the rest of the configuration

        Assert.Equal("pwa-chrome", (string?)page["type"]);

        var own = new JsonObject { ["type"] = "chrome", ["request"] = "launch", ["userDataDir"] = false, ["webRoot"] = "D:/www" };
        Assert.False(DebugLaunch.NeedsDataFolder(Browser(), own));
        DebugLaunch.ApplyDefaults(Browser(), own, @"C:\site", null);
        Assert.False((bool)own["userDataDir"]!);
        Assert.Equal("D:/www", (string?)own["webRoot"]);
        Assert.Equal("pwa-chrome", (string?)own["type"]); // VS Code's older name: the adapter does not know it
    }

    [Fact]
    public void Defaults_that_need_a_folder_are_left_out_without_one_and_attach_has_no_profile()
    {
        var page = new JsonObject { ["request"] = "launch" };
        DebugLaunch.ApplyDefaults(Browser(), page, null, @"C:\data");
        Assert.False(page.ContainsKey("webRoot"));

        var attach = new JsonObject { ["request"] = "attach", ["port"] = 9222 };
        Assert.False(DebugLaunch.NeedsDataFolder(Browser(), attach));
        DebugLaunch.ApplyDefaults(Browser(), attach, @"C:\site", null);
        Assert.False(attach.ContainsKey("userDataDir"));
    }

    [Fact]
    public void The_console_shows_text_without_color_codes()
    {
        Assert.Equal("Download React [0m]", DebugConsoleText.Plain("\x1b[0m\x1b[1mDownload\x1b[38;5;12m React [0m]\x1b[0m"));
        Assert.Equal("plain", DebugConsoleText.Plain("plain"));
    }

    [Fact]
    public async Task A_profile_another_browser_uses_is_not_shared()
    {
        var folder = Path.Combine(Path.GetTempPath(), "atoll-profile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.Equal(folder, await DebugLaunch.FreeDataFolderAsync(folder, TimeSpan.Zero));
            using (new FileStream(Path.Combine(folder, "lockfile"), FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                Assert.Equal(folder + "-2", await DebugLaunch.FreeDataFolderAsync(folder, TimeSpan.Zero));
            }

            Assert.Equal(folder, await DebugLaunch.FreeDataFolderAsync(folder, TimeSpan.Zero)); // a leftover file locks nothing
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Of_two_browsers_the_installed_one_debugs_a_page()
    {
        var registry = new Atoll.Core.Languages.LanguageRegistry([new Atoll.Core.Languages.LanguagePack("js", @"C:\p",
            new Atoll.Core.Languages.PluginContributions { Debuggers = { Browser("pwa-chrome", "chrome.exe"), Browser("pwa-msedge", "edge.exe") } })]);

        Assert.Equal("pwa-chrome", registry.DebuggerFor("html", _ => true)!.Type);
        Assert.Equal("pwa-msedge", registry.DebuggerFor("html", f => f == "edge.exe")!.Type);
        Assert.Equal("pwa-chrome", registry.DebuggerFor("html", _ => false)!.Type); // the adapter then says what is missing
        Assert.Null(registry.DebuggerFor("typescriptreact")); // part of a page: breakpoints, but no F5 by itself
        Assert.True(registry.TakesBreakpoints("typescriptreact"));
        Assert.True(registry.TakesBreakpoints("html"));
        Assert.False(registry.TakesBreakpoints("css"));
    }
}
