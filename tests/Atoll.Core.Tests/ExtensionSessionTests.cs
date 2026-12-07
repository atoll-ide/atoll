using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using Atoll.Core.Extensions;
using Atoll.Core.Rpc;
using Xunit;

namespace Atoll.Core.Tests;

public sealed class ExtensionSessionTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30); // a ceiling, not a delay (slow CI machines)

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ide-ext-" + Guid.NewGuid().ToString("N"));
    private readonly FakeHost _host = new();
    private readonly List<FakeExtension> _started = new();
    private ExtensionSession? _session;

    public void Dispose()
    {
        _session?.Dispose();
        foreach (var extension in _started)
        {
            extension.Side.Dispose();
        }

        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    /// <summary>A session whose "process" is an in-memory extension set up by <paramref name="setup"/>.</summary>
    private ExtensionSession Session(Action<FakeExtension>? setup = null, bool keepAlive = false)
    {
        var spec = new ProcessSpec { Command = "todo.exe", KeepAlive = keepAlive };
        _session = new ExtensionSession(new ExtensionStart("todo", "1.0.0", _root, spec, Path.Combine(_root, "data")), _host, _ =>
        {
            var extension = new FakeExtension();
            setup?.Invoke(extension);
            lock (_started)
            {
                _started.Add(extension);
            }

            return extension.Ide;
        });
        return _session;
    }

    private int Starts { get { lock (_started) { return _started.Count; } } }

    [Fact]
    public async Task Starts_on_the_first_command_and_introduces_the_IDE()
    {
        var session = Session(e => e.Answers["command/execute"] = p => new { ran = p.GetProperty("command").GetString() });
        Assert.Equal(0, Starts);

        var result = await session.ExecuteCommandAsync("todo.refresh").WaitAsync(Wait);

        Assert.Equal("todo.refresh", result.GetProperty("ran").GetString());
        Assert.Equal(ExtensionState.Running, session.State);
        Assert.Equal(1, Starts);
        var init = _started[0].Received["initialize"];
        Assert.Equal(2, init.GetProperty("apiVersion").GetInt32());
        Assert.Equal(@"C:\proj", init.GetProperty("rootFolder").GetString());
        Assert.Equal("dark", init.GetProperty("theme").GetString());
        Assert.Equal("todo", init.GetProperty("extension").GetProperty("id").GetString());
        Assert.True(Directory.Exists(Path.Combine(_root, "data")));

        await session.ExecuteCommandAsync("todo.refresh").WaitAsync(Wait);
        Assert.Equal(1, Starts); // the same process
    }

    [Fact]
    public async Task Requests_from_the_extension_reach_the_IDE()
    {
        var session = Session();
        await session.EnsureStartedAsync().WaitAsync(Wait);
        var extension = _started[0].Side;
        _host.Answer = "Да";

        var answer = await extension.RequestAsync("window/message", new { kind = "question", text = "Удалить?", buttons = new[] { "Да", "Нет" } }).WaitAsync(Wait);
        await extension.RequestAsync("editor/openFile", new { path = @"C:\proj\a.cs", line = 9, character = 2 }).WaitAsync(Wait);
        var active = await extension.RequestAsync("editor/activeFile", null).WaitAsync(Wait);
        var unknown = await Assert.ThrowsAsync<RpcException>(() => extension.RequestAsync("editor/explode", null).WaitAsync(Wait));
        var noPath = await Assert.ThrowsAsync<RpcException>(() => extension.RequestAsync("editor/openFile", new { line = 1 }).WaitAsync(Wait));
        extension.Notify("window/status", new { text = "Найдено 3" });
        extension.Notify("view/update", new { view = "todo.list", content = new { type = "text", text = "привет" } });

        Assert.Equal("Да", answer.GetProperty("button").GetString());
        Assert.Equal(("question", "Удалить?", "Да,Нет"), _host.Messages.Single());
        Assert.Equal((@"C:\proj\a.cs", 9, 2), _host.Opened.Single());
        Assert.Equal(@"C:\proj\b.cs", active.GetProperty("path").GetString());
        Assert.Equal(RpcException.MethodNotFound, unknown.Code);
        Assert.Equal(RpcException.InvalidParams, noPath.Code);
        await WaitFor(() => _host.Status == "Найдено 3" && _host.Views.ContainsKey("todo.list"));
        Assert.Equal("привет", _host.Views["todo.list"].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Events_go_only_to_a_running_extension_that_subscribed()
    {
        var session = Session(e => e.Answers["initialize"] = _ => new { subscriptions = new[] { "file/saved" } });

        session.NotifyEvent("file/saved", new { path = "a" });
        Assert.Equal(0, Starts); // events never start the process

        await session.EnsureStartedAsync().WaitAsync(Wait);
        session.NotifyEvent("editor/activeFileChanged", new { path = "x" });
        session.NotifyEvent("file/saved", new { path = @"C:\proj\a.cs" });

        await WaitFor(() => _started[0].Received.ContainsKey("file/saved"));
        Assert.Equal(@"C:\proj\a.cs", _started[0].Received["file/saved"].GetProperty("path").GetString());
        Assert.False(_started[0].Received.ContainsKey("editor/activeFileChanged"));
    }

    [Fact]
    public async Task Stopped_when_idle_and_no_tab_is_open_then_started_again()
    {
        var session = Session(e => e.Answers["view/open"] = _ => new { type = "text", text = "пусто" });
        var view = await session.OpenViewAsync("todo.list").WaitAsync(Wait);
        Assert.Equal("пусто", view.GetProperty("text").GetString());

        Assert.False(session.CheckIdle(DateTime.UtcNow + TimeSpan.FromMinutes(11))); // the tab is open
        session.CloseView("todo.list");
        Assert.False(session.CheckIdle(DateTime.UtcNow + TimeSpan.FromMinutes(5)));
        Assert.True(session.CheckIdle(DateTime.UtcNow + TimeSpan.FromMinutes(11)));

        await WaitFor(() => session.State == ExtensionState.Idle);
        // Notifications reach the fake extension on its own thread: under load "exit" may come a moment later.
        await WaitFor(() => _started[0].Received.ContainsKey("view/close")
                            && _started[0].Received.ContainsKey("shutdown")
                            && _started[0].Received.ContainsKey("exit"));

        await session.ExecuteCommandAsync("todo.refresh").WaitAsync(Wait);
        Assert.Equal(2, Starts);
        Assert.Equal(ExtensionState.Running, session.State);
    }

    [Fact]
    public async Task KeepAlive_is_not_stopped_when_idle()
    {
        var session = Session(keepAlive: true);
        await session.EnsureStartedAsync().WaitAsync(Wait);

        Assert.False(session.CheckIdle(DateTime.UtcNow + TimeSpan.FromHours(1)));
        Assert.Equal(ExtensionState.Running, session.State);
    }

    [Fact]
    public async Task After_a_crash_it_starts_again_but_gives_up_after_three_quick_ones()
    {
        var session = Session();
        for (var i = 1; i <= ExtensionSession.MaxCrashes; i++)
        {
            await session.ExecuteCommandAsync("todo.refresh").WaitAsync(Wait);
            _started[i - 1].Side.Dispose(); // the process dies
            var expected = i < ExtensionSession.MaxCrashes ? ExtensionState.Crashed : ExtensionState.Failed;
            await WaitFor(() => session.State == expected);
            Assert.Contains("exited by itself", session.Error);
        }

        var error = await Assert.ThrowsAsync<RpcException>(() => session.ExecuteCommandAsync("todo.refresh").WaitAsync(Wait));
        Assert.Contains("disabled and enabled", error.Message);
        Assert.Equal(ExtensionSession.MaxCrashes, Starts);
    }

    [Fact]
    public async Task No_answer_to_initialize_is_a_crash_with_a_reason()
    {
        var session = Session(e => e.Answers["initialize"] = _ => throw new RpcException(-32000, "нет файла настроек"));

        var error = await Assert.ThrowsAsync<RpcException>(() => session.ExecuteCommandAsync("todo.refresh").WaitAsync(Wait));

        Assert.Contains("нет файла настроек", error.Message);
        Assert.Equal(ExtensionState.Crashed, session.State);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > until)
            {
                throw new TimeoutException("условие не выполнилось");
            }

            await Task.Delay(10);
        }
    }

    /// <summary>An extension in memory: answers requests from <see cref="Answers"/> (default: null) and records what it got.</summary>
    private sealed class FakeExtension
    {
        public FakeExtension()
        {
            var toExtension = new AnonymousPipeServerStream(PipeDirection.Out);
            var extensionIn = new AnonymousPipeClientStream(PipeDirection.In, toExtension.ClientSafePipeHandle);
            var toIde = new AnonymousPipeServerStream(PipeDirection.Out);
            var ideIn = new AnonymousPipeClientStream(PipeDirection.In, toIde.ClientSafePipeHandle);
            Ide = new RpcConnection(ideIn, toExtension);
            Side = new RpcConnection(extensionIn, toIde);
            Side.RequestHandler = (method, p) =>
            {
                Received[method] = p.ValueKind == JsonValueKind.Undefined ? default : p.Clone();
                return Answers.TryGetValue(method, out var answer) ? answer(p) : null;
            };
            Side.NotificationReceived += (method, p) => Received[method] = p.ValueKind == JsonValueKind.Undefined ? default : p.Clone();
        }

        public RpcConnection Ide { get; }

        public RpcConnection Side { get; }

        public ConcurrentDictionary<string, Func<JsonElement, object?>> Answers { get; } = new();

        public ConcurrentDictionary<string, JsonElement> Received { get; } = new();
    }

    private sealed class FakeHost : IExtensionHostSide
    {
        public string? Answer;
        public string? Status;
        public readonly ConcurrentQueue<(string, string, string)> Messages = new();
        public readonly ConcurrentQueue<(string, int, int)> Opened = new();
        public readonly ConcurrentDictionary<string, JsonElement> Views = new();

        public string? RootFolder => @"C:\proj";
        public bool IsDarkTheme => true;
        public string? ActiveFile => @"C:\proj\b.cs";

        public void SetStatus(string text) => Status = text;

        public Task<string?> ShowMessageAsync(string kind, string text, IReadOnlyList<string> buttons)
        {
            Messages.Enqueue((kind, text, string.Join(",", buttons)));
            return Task.FromResult(Answer);
        }

        public Task<string?> AskInputAsync(string title, string prompt, string value) => Task.FromResult<string?>(value);

        public Task OpenFileAsync(string path, int line, int character)
        {
            Opened.Enqueue((path, line, character));
            return Task.CompletedTask;
        }

        public void OpenDiff(string title, string path, string diff) { }

        public void UpdateView(string viewId, JsonElement content) => Views[viewId] = content;

        public void Log(string extensionId, string text) { }
    }
}
