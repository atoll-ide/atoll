using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using AgentsPlugin.Acp;
using Atoll.Core.Rpc;

namespace AgentsPlugin.Tests;

/// <summary>An agent played by the test over a real connection (one message per line), and the client under test.</summary>
public sealed class AcpClientTests : IDisposable
{
    // A ceiling, not a delay: a busy CI machine needs seconds to start the fake agent the first time.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly RpcConnection _agent;
    private readonly FakeHost _host = new();
    private readonly AcpClient _client;
    private readonly ConcurrentQueue<(string Method, JsonElement Params)> _agentNotifications = new();

    public AcpClientTests()
    {
        var toAgent = new AnonymousPipeServerStream(PipeDirection.Out);
        var agentIn = new AnonymousPipeClientStream(PipeDirection.In, toAgent.ClientSafePipeHandle);
        var toClient = new AnonymousPipeServerStream(PipeDirection.Out);
        var clientIn = new AnonymousPipeClientStream(PipeDirection.In, toClient.ClientSafePipeHandle);
        _agent = new RpcConnection(agentIn, toClient, RpcFramingKind.Lines);
        _agent.NotificationReceived += (method, p) => _agentNotifications.Enqueue((method, p.Clone()));
        _client = new AcpClient(new RpcConnection(clientIn, toAgent, RpcFramingKind.Lines), _host);
    }

    public void Dispose()
    {
        _client.Dispose();
        _agent.Dispose();
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private void Update(string sessionId, string update) =>
        _agent.Notify("session/update", new { sessionId, update = Json(update) });

    [Fact]
    public async Task Initialize_sends_the_capabilities_and_reads_what_Codex_answers()
    {
        JsonElement sent = default;
        _agent.RequestHandler = (method, p) =>
        {
            sent = p.Clone();
            return Json("""
                {"protocolVersion":1,"agentInfo":{"name":"@agentclientprotocol/codex-acp","title":"Codex","version":"2.12.1"},
                 "agentCapabilities":{"loadSession":true,"promptCapabilities":{"embeddedContext":true,"image":true}},
                 "authMethods":[{"id":"api-key","name":"API Key","description":"Use an API key to authenticate"},
                                {"id":"chat-gpt","name":"ChatGPT","description":"Use ChatGPT to authenticate"},
                                {"id":"terminal-login","name":"Terminal","type":"terminal","args":["--login"],"env":{"X":"1"}}]}
                """);
        };

        var result = await _client.InitializeAsync("Atoll", "1.0").WaitAsync(Wait);

        Assert.Equal(1, sent.GetProperty("protocolVersion").GetInt32());
        Assert.True(sent.GetProperty("clientCapabilities").GetProperty("fs").GetProperty("writeTextFile").GetBoolean());
        Assert.False(sent.GetProperty("clientCapabilities").GetProperty("terminal").GetBoolean());
        Assert.Equal("Codex", result.Agent.Title);
        Assert.Equal("2.12.1", result.Agent.Version);
        Assert.True(result.CanLoadSession);
        Assert.True(result.AcceptsImages);
        Assert.Equal(["api-key", "chat-gpt", "terminal-login"], result.AuthMethods.Select(m => m.Id));
        Assert.Equal("agent", result.AuthMethods[1].Type);
        Assert.Equal("terminal", result.AuthMethods[2].Type);
        Assert.Equal(["--login"], result.AuthMethods[2].Args);
        Assert.Equal("1", result.AuthMethods[2].Env["X"]);
    }

    [Fact]
    public void Capabilities_for_mcp_and_sessions_as_codex_acp_2_12_1_reports_them()
    {
        var info = AcpParser.Initialize(Json("""
            {"protocolVersion":1,"agentInfo":{"name":"@agentclientprotocol/codex-acp","title":"Codex","version":"2.12.1"},
             "agentCapabilities":{"loadSession":true,"promptCapabilities":{"embeddedContext":true,"image":true},
               "sessionCapabilities":{"resume":{},"list":{},"close":{},"delete":{},"fork":{}},
               "mcpCapabilities":{"acp":true,"http":true,"sse":false}},
             "authMethods":[]}
            """));

        Assert.True(info.CanLoadSession);
        Assert.True(info.McpHttp);
        Assert.False(info.McpSse);
        Assert.True(info.CanListSessions);
        Assert.True(info.CanDeleteSessions);

        var bare = AcpParser.Initialize(Json("""{"protocolVersion":1,"agentCapabilities":{}}"""));
        Assert.False(bare.McpHttp || bare.CanListSessions || bare.CanDeleteSessions);
    }

    [Fact]
    public async Task Session_list_reads_every_page_and_puts_the_newest_first()
    {
        var asked = new List<JsonElement>();
        _agent.RequestHandler = (method, p) =>
        {
            Assert.Equal("session/list", method);
            lock (asked)
            {
                asked.Add(p.Clone());
            }

            return p.TryGetProperty("cursor", out _)
                ? Json("""{"sessions":[{"sessionId":"old","cwd":"C:\\p","updatedAt":"2026-12-01T10:00:00Z"}]}""")
                : Json("""
                    {"sessions":[{"sessionId":"mid","cwd":"C:\\p","title":"Fix the build","updatedAt":"2026-12-05T10:00:00Z"},
                                 {"sessionId":"new","cwd":"C:\\p","updatedAt":"2026-12-10T10:00:00Z"},
                                 {"cwd":"C:\\p"}],
                     "nextCursor":"page2"}
                    """);
        };

        var sessions = await _client.ListSessionsAsync(@"C:\p").WaitAsync(Wait);

        Assert.Equal(["new", "mid", "old"], sessions.Select(s => s.SessionId)); // the entry without an id is left out
        Assert.Equal("Fix the build", sessions[1].Title);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero), sessions[0].UpdatedAt);
        Assert.Equal(2, asked.Count);
        Assert.Equal(@"C:\p", asked[0].GetProperty("cwd").GetString());
        Assert.Equal("page2", asked[1].GetProperty("cursor").GetString());
    }

    [Fact]
    public async Task Deleting_a_session_that_is_gone_counts_as_deleted()
    {
        var calls = 0;
        _agent.RequestHandler = (method, p) =>
        {
            Assert.Equal("session/delete", method);
            Assert.Equal("s1", p.GetProperty("sessionId").GetString());
            return Interlocked.Increment(ref calls) == 1 ? Json("{}") : throw new RpcException(-32002, "Resource not found");
        };

        await _client.DeleteSessionAsync("s1").WaitAsync(Wait);
        await _client.DeleteSessionAsync("s1").WaitAsync(Wait); // -32002: no exception
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Mcp_servers_go_to_session_new_and_session_load_in_acps_shape()
    {
        var sent = new List<(string Method, JsonElement Params)>();
        _agent.RequestHandler = (method, p) =>
        {
            lock (sent)
            {
                sent.Add((method, p.Clone()));
            }

            return Json("""{"sessionId":"s1"}""");
        };
        var servers = AgentsPlugin.Mcp.McpConfig.Parse("""
            { "mcpServers": { "files": { "command": "node", "args": ["fs.js"], "env": { "K": "v" } },
                              "web": { "url": "https://x/mcp" } } }
            """, @"C:\me\mcp.json", AgentsPlugin.Mcp.McpOrigin.User, @"C:\p", _ => null, c => @"C:\bin\" + c + ".exe")
            .Select(s => s.ToAcp()).ToArray();

        await _client.NewSessionAsync(@"C:\p", servers).WaitAsync(Wait);
        await _client.LoadSessionAsync("s1", @"C:\p", servers).WaitAsync(Wait);

        Assert.Equal(["session/new", "session/load"], sent.Select(s => s.Method));
        foreach (var (_, p) in sent)
        {
            var list = p.GetProperty("mcpServers");
            Assert.Equal(2, list.GetArrayLength());
            Assert.Equal(@"C:\bin\node.exe", list[0].GetProperty("command").GetString());
            Assert.Equal("K", list[0].GetProperty("env")[0].GetProperty("name").GetString());
            Assert.Equal("http", list[1].GetProperty("type").GetString());
            Assert.Equal(0, list[1].GetProperty("headers").GetArrayLength());
        }
    }

    [Fact]
    public async Task A_new_session_has_the_modes_and_settings_of_the_agent()
    {
        JsonElement sent = default;
        _agent.RequestHandler = (_, p) =>
        {
            sent = p.Clone();
            return Json("""
                {"sessionId":"s1",
                 "modes":{"availableModes":[{"id":"read-only","name":"Read-only","description":"Requires approval to edit files"},
                                            {"id":"agent","name":"Auto review"}],"currentModeId":"agent"},
                 "configOptions":[{"id":"model","name":"Model","category":"model","type":"select","currentValue":"gpt-a",
                                   "options":[{"value":"gpt-a","name":"A"},{"value":"gpt-b","name":"B","description":"bigger"}]},
                                  {"id":"flag","name":"Some toggle","type":"boolean","currentValue":true}]}
                """);
        };

        var session = await _client.NewSessionAsync(@"C:\work\project").WaitAsync(Wait);

        Assert.Equal(@"C:\work\project", sent.GetProperty("cwd").GetString());
        Assert.Equal(0, sent.GetProperty("mcpServers").GetArrayLength());
        Assert.Equal("s1", session.SessionId);
        Assert.Equal(["read-only", "agent"], session.Modes.Select(m => m.Id));
        Assert.Equal("agent", session.CurrentModeId);
        var model = Assert.Single(session.ConfigOptions); // only lists of values are shown
        Assert.Equal("gpt-a", model.CurrentValue);
        Assert.Equal("bigger", model.Choices[1].Description);
    }

    [Fact]
    public async Task A_turn_streams_text_and_a_command_with_its_output_into_the_transcript()
    {
        var transcript = new Transcript(new SessionState("s1", [], null, []));
        _client.Updated += (session, update) =>
        {
            lock (transcript)
            {
                transcript.Apply(update);
            }
        };
        _agent.RequestHandler = (method, p) =>
        {
            Assert.Equal("session/prompt", method);
            Update("s1", """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Сейчас "}}""");
            Update("s1", """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"проверю."}}""");
            Update("s1", """{"sessionUpdate":"tool_call","toolCallId":"t1","kind":"execute","title":"Get-Content README.md","status":"in_progress","rawInput":{"command":"Get-Content README.md"}}""");
            Update("s1", """{"sessionUpdate":"tool_call_update","toolCallId":"t1","_meta":{"terminal_output_delta":{"data":"line 1\r\n"}}}""");
            Update("s1", """{"sessionUpdate":"tool_call_update","toolCallId":"t1","_meta":{"terminal_output_delta":{"data":"line 2"}}}""");
            Update("s1", """{"sessionUpdate":"tool_call_update","toolCallId":"t1","status":"completed","_meta":{"terminal_exit":{"exit_code":0}}}""");
            Update("s1", """{"sessionUpdate":"usage_update","used":25468,"size":475000}""");
            Update("s1", """{"sessionUpdate":"something_new","x":1}""");
            Update("s1", """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Готово."}}""");
            return Json("""{"stopReason":"end_turn"}""");
        };

        var stop = await _client.PromptAsync("s1", [new PromptText("прочитай README")]).WaitAsync(Wait);
        await Task.Delay(100); // notifications sent before the answer are raised before it, but on another thread

        Assert.Equal(StopReason.EndTurn, stop);
        lock (transcript)
        {
            Assert.Equal(3, transcript.Items.Count);
            Assert.Equal("Сейчас проверю.", ((TextItem)transcript.Items[0]).Text);
            var call = (ToolCallItem)transcript.Items[1];
            Assert.Equal("execute", call.Kind);
            Assert.Equal("Get-Content README.md", call.Command);
            Assert.Equal("line 1\r\nline 2", call.Output);
            Assert.Equal(ToolCallStatus.Completed, call.Status);
            Assert.Equal(0, call.ExitCode);
            Assert.Equal("Готово.", ((TextItem)transcript.Items[2]).Text);
            Assert.Equal(25468, transcript.Usage!.Used);
        }
    }

    [Fact]
    public async Task Stopping_a_turn_tells_the_agent_and_answers_its_open_permission_request_cancelled()
    {
        var permissionAnswer = new TaskCompletionSource<JsonElement>();
        var promptAnswer = new TaskCompletionSource<object?>();
        _host.Permission = (_, token) => new TaskCompletionSource<string?>().Task; // the user never answers
        _agent.RequestHandler = (method, parameters) =>
        {
            if (method == "session/prompt")
            {
                _ = AskAsync();
                async Task AskAsync()
                {
                    var answer = await _agent.RequestAsync("session/request_permission", Json("""
                        {"sessionId":"s1","toolCall":{"toolCallId":"t1","title":"rm -rf x","kind":"execute"},
                         "options":[{"optionId":"yes","name":"Yes","kind":"allow_once"},{"optionId":"no","name":"No","kind":"reject_once"}]}
                        """));
                    permissionAnswer.SetResult(answer);
                }
                return promptAnswer.Task;
            }

            return null;
        };

        using var stop = new CancellationTokenSource();
        var turn = _client.PromptAsync("s1", [new PromptText("удали")], stop.Token);
        await WaitUntil(() => _host.PermissionsAsked == 1);
        stop.Cancel();

        var permission = await permissionAnswer.Task.WaitAsync(Wait);
        Assert.Equal("cancelled", permission.GetProperty("outcome").GetProperty("outcome").GetString());
        await WaitUntil(() => _agentNotifications.Any(n => n.Method == "session/cancel" && n.Params.GetProperty("sessionId").GetString() == "s1"));

        promptAnswer.SetResult(Json("""{"stopReason":"cancelled"}"""));
        Assert.Equal(StopReason.Cancelled, await turn.WaitAsync(Wait));
    }

    [Fact]
    public async Task A_permission_answer_is_the_chosen_option_and_an_unknown_choice_is_cancelled()
    {
        var request = Json("""
            {"sessionId":"s1","toolCall":{"toolCallId":"t1","title":"edit","kind":"edit",
              "content":[{"type":"diff","path":"C:\\p\\a.txt","oldText":"old","newText":"new"}],
              "rawInput":{"command":["git","apply"]}},
             "options":[{"optionId":"allow","name":"Yes","kind":"allow_once"}]}
            """);

        _host.Permission = (r, _) => Task.FromResult<string?>("allow");
        var chosen = await _agent.RequestAsync("session/request_permission", request).WaitAsync(Wait);
        _host.Permission = (r, _) => Task.FromResult<string?>("not-an-option");
        var unknown = await _agent.RequestAsync("session/request_permission", request).WaitAsync(Wait);
        _host.Permission = (r, _) => Task.FromResult<string?>(null);
        var dismissed = await _agent.RequestAsync("session/request_permission", request).WaitAsync(Wait);

        Assert.Equal("selected", chosen.GetProperty("outcome").GetProperty("outcome").GetString());
        Assert.Equal("allow", chosen.GetProperty("outcome").GetProperty("optionId").GetString());
        Assert.Equal("cancelled", unknown.GetProperty("outcome").GetProperty("outcome").GetString());
        Assert.Equal("cancelled", dismissed.GetProperty("outcome").GetProperty("outcome").GetString());

        var asked = _host.LastPermission!;
        Assert.Equal("git apply", asked.Command);
        var diff = Assert.Single(asked.Diffs);
        Assert.Equal((@"C:\p\a.txt", "old", "new"), (diff.Path, diff.OldText, diff.NewText));
    }

    [Fact]
    public async Task Files_are_read_and_written_through_the_host_only_by_absolute_path()
    {
        var path = Path.Combine(Path.GetTempPath(), "atoll-acp", "a.txt");
        _host.Files[path] = "из редактора";

        var read = await _agent.RequestAsync("fs/read_text_file", new { sessionId = "s1", path, line = 2, limit = 3 }).WaitAsync(Wait);
        await _agent.RequestAsync("fs/write_text_file", new { sessionId = "s1", path, content = "новое" }).WaitAsync(Wait);
        var relative = await Assert.ThrowsAsync<RpcException>(() =>
            _agent.RequestAsync("fs/read_text_file", new { sessionId = "s1", path = "a.txt" }).WaitAsync(Wait));
        var unknown = await Assert.ThrowsAsync<RpcException>(() =>
            _agent.RequestAsync("terminal/create", new { sessionId = "s1", command = "x" }).WaitAsync(Wait));

        Assert.Equal("из редактора", read.GetProperty("content").GetString());
        Assert.Equal((2, 3), _host.LastRead);
        Assert.Equal("новое", _host.Files[path]);
        Assert.Equal(RpcException.InvalidParams, relative.Code);
        Assert.Equal(RpcException.MethodNotFound, unknown.Code);
    }

    [Fact]
    public async Task Prompt_files_go_as_embedded_resources_or_links()
    {
        JsonElement sent = default;
        _agent.RequestHandler = (_, p) =>
        {
            sent = p.Clone();
            return Json("""{"stopReason":"end_turn"}""");
        };

        await _client.PromptAsync("s1", [
            new PromptText("посмотри"),
            new PromptFile(@"C:\p\a b.cs", "class A {}", "text/x-csharp"),
            new PromptFile(@"C:\p\big.log", null),
        ]).WaitAsync(Wait);

        var blocks = sent.GetProperty("prompt").EnumerateArray().ToList();
        Assert.Equal("text", blocks[0].GetProperty("type").GetString());
        Assert.Equal("resource", blocks[1].GetProperty("type").GetString());
        Assert.Equal("file:///C:/p/a%20b.cs", blocks[1].GetProperty("resource").GetProperty("uri").GetString());
        Assert.Equal("class A {}", blocks[1].GetProperty("resource").GetProperty("text").GetString());
        Assert.Equal("resource_link", blocks[2].GetProperty("type").GetString());
        Assert.Equal("big.log", blocks[2].GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_second_prompt_in_the_same_session_while_one_runs_is_refused()
    {
        var answer = new TaskCompletionSource<object?>();
        _agent.RequestHandler = (_, _) => answer.Task;

        var first = _client.PromptAsync("s1", [new PromptText("1")]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _client.PromptAsync("s1", [new PromptText("2")]));

        answer.SetResult(Json("""{"stopReason":"end_turn"}"""));
        Assert.Equal(StopReason.EndTurn, await first.WaitAsync(Wait));
    }

    [Fact]
    public async Task When_the_agent_goes_away_the_turn_fails_and_Exited_is_raised()
    {
        var exited = new TaskCompletionSource();
        _client.Exited += () => exited.TrySetResult();
        _agent.RequestHandler = (_, _) => new TaskCompletionSource<object?>().Task;

        var turn = _client.PromptAsync("s1", [new PromptText("1")]);
        await Task.Delay(50);
        _agent.Dispose();

        await exited.Task.WaitAsync(Wait);
        var error = await Assert.ThrowsAsync<RpcException>(() => turn.WaitAsync(Wait));
        Assert.Equal("the agent stopped", error.Message);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > until)
            {
                throw new TimeoutException();
            }

            await Task.Delay(10);
        }
    }

    private sealed class FakeHost : IAcpClientHost
    {
        public ConcurrentDictionary<string, string> Files { get; } = new();

        public Func<PermissionRequest, CancellationToken, Task<string?>> Permission { get; set; } = (_, _) => Task.FromResult<string?>(null);

        public PermissionRequest? LastPermission { get; private set; }

        public int PermissionsAsked;

        public (int?, int?) LastRead { get; private set; }

        public Task<string?> RequestPermissionAsync(PermissionRequest request, CancellationToken cancellationToken)
        {
            LastPermission = request;
            Interlocked.Increment(ref PermissionsAsked);
            return Permission(request, cancellationToken);
        }

        public Task<string> ReadTextFileAsync(string path, int? line, int? limit, CancellationToken cancellationToken)
        {
            LastRead = (line, limit);
            return Task.FromResult(Files[path]);
        }

        public Task WriteTextFileAsync(string path, string content, CancellationToken cancellationToken)
        {
            Files[path] = content;
            return Task.CompletedTask;
        }
    }
}
