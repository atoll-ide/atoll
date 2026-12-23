using System.IO.Pipes;
using AgentsPlugin.Acp;
using AgentsPlugin.Setup;
using Atoll.Core.Rpc;
using Atoll.Languages.Lsp;

namespace AgentsPlugin.Tests;

public sealed class CodexLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-codex-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string Touch(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    [Fact]
    public void PATH_comes_first_then_the_newest_editor_copy_for_this_platform()
    {
        var onPath = Touch("bin", "codex.exe");
        var old = Touch("home", ".vscode", "extensions", "openai.chatgpt-26.900.1-win32-x64", "bin", "windows-x86_64", "codex.exe");
        var newest = Touch("home", ".cursor", "extensions", "openai.chatgpt-26.1120.50957-win32-x64", "bin", "windows-x86_64", "codex.exe");
        Touch("home", ".vscode", "extensions", "openai.chatgpt-27.0.0-win32-arm64", "bin", "windows-aarch64", "codex.exe"); // other platform
        Directory.CreateDirectory(Path.Combine(_root, "home", ".vscode", "extensions", "openai.chatgpt-28.0.0-win32-x64")); // no program

        var found = CodexLocator.FindAll(Path.Combine(_root, "home"),
            [Path.Combine(_root, "bin"), Path.Combine(_root, "bin") + "\\", Path.Combine(_root, "missing"), "\"" + Path.Combine(_root, "bin") + "\""],
            "win32-x64");

        Assert.Equal([onPath, newest, old], found.Select(c => c.Path));
        Assert.Equal(["PATH", "Cursor", "VS Code"], found.Select(c => c.Source));
        Assert.Equal(new Version(26, 1120, 50957), found[1].Version);
    }

    [Fact]
    public void Nothing_found_is_an_empty_list() =>
        Assert.Empty(CodexLocator.FindAll(Path.Combine(_root, "nobody"), [], "win32-x64"));
}

public sealed class CodexSetupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-setup-" + Guid.NewGuid().ToString("N"));
    private readonly ServerInstaller _installer;

    public CodexSetupTests() =>
        _installer = new ServerInstaller(Path.Combine(_root, "plugins"), Path.Combine(_root, "packages"), new NodeRuntime(Path.Combine(_root, "node")));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static void Write(string path, string text = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void InstallNode()
    {
        Write(Path.Combine(_root, "node", "v24.11.1", "node.exe"));
        Write(Path.Combine(_root, "node", "v24.11.1", "node_modules", "npm", "bin", "npm-cli.js"));
    }

    /// <summary>What a finished install leaves in the store: the package with its bin, the stamp, the plugin's reference.</summary>
    private void InstallPackage(Atoll.Core.Languages.ServerDefinition definition, string bin, string? program = null)
    {
        var folder = _installer.FolderOf(definition);
        var package = Path.Combine(folder, "node_modules", definition.Npm!.BinPackage);
        Write(Path.Combine(package, "package.json"), $$"""{ "bin": { "{{definition.Npm.BinPackage.Split('/').Last()}}": "{{bin}}" } }""");
        Write(Path.Combine(package, bin));
        if (program is not null)
        {
            Write(Path.Combine(folder, program));
        }

        Write(Path.Combine(folder, "ide-packages.txt"), definition.InstallKey);
        Write(Path.Combine(folder, ".users", $"{definition.PluginId}+{definition.Id}"));
    }

    [Fact]
    public void On_a_bare_machine_everything_is_missing()
    {
        var state = new CodexSetup(_installer, () => []).Check();

        Assert.True(state.NeedsNode);
        Assert.True(state.NeedsAdapter);
        Assert.True(state.NeedsCodex);
        Assert.False(state.IsReady);
        Assert.Equal("Codex was not found", new CodexSetup(_installer, () => []).Launch().Problem);
    }

    [Fact]
    public void The_adapter_is_installed_without_its_bundled_Codex()
    {
        Assert.True(CodexSetup.Adapter.Npm!.OmitOptional);
        Assert.Equal("@agentclientprotocol/codex-acp@2.12.1 --omit=optional", CodexSetup.Adapter.PackageList);
        Assert.False(CodexSetup.Codex.Npm!.OmitOptional);
    }

    [Fact]
    public void The_users_copy_of_Codex_is_used_and_passed_to_the_adapter()
    {
        InstallNode();
        InstallPackage(CodexSetup.Adapter, "dist/index.js");
        var own = new CodexCopy(@"C:\Users\u\.vscode\extensions\openai.chatgpt-1.0.0-win32-x64\bin\windows-x86_64\codex.exe", "VS Code", new Version(1, 0, 0));
        var setup = new CodexSetup(_installer, () => [own]);

        var state = setup.Check();
        var (launch, problem) = setup.Launch();

        Assert.True(state.IsReady);
        Assert.Null(problem);
        Assert.EndsWith("node.exe", launch!.FileName);
        Assert.EndsWith(Path.Combine("codex-acp", "dist", "index.js"), launch.Arguments[0]);
        Assert.Equal(own.Path, launch.Environment["CODEX_PATH"]);
    }

    [Fact]
    public void Without_a_copy_the_downloaded_Codex_is_found_in_its_package()
    {
        InstallNode();
        InstallPackage(CodexSetup.Adapter, "dist/index.js");
        Assert.True(new CodexSetup(_installer, () => []).Check().NeedsCodex);

        InstallPackage(CodexSetup.Codex, "bin/codex.js", Path.Combine("node_modules", "@openai", "codex-win32-x64", "vendor", "x86_64-pc-windows-msvc", "codex", "codex.exe"));
        var state = new CodexSetup(_installer, () => []).Check();

        Assert.True(state.IsReady);
        Assert.Equal("Atoll", state.Codex!.Source);
        Assert.EndsWith("codex.exe", state.Codex.Path);
    }
}

public sealed class AgentConnectionTests : IDisposable
{
    // A ceiling, not a delay: a busy CI machine needs seconds to start the fake agent the first time.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private readonly List<RpcConnection> _agents = new();
    private int _starts;

    public void Dispose()
    {
        foreach (var agent in _agents)
        {
            agent.Dispose();
        }
    }

    /// <summary>A new fake agent process: answers "initialize" with the given protocol version.</summary>
    private AcpClient StartAgent(int protocolVersion = 1)
    {
        Interlocked.Increment(ref _starts);
        var toAgent = new AnonymousPipeServerStream(PipeDirection.Out);
        var agentIn = new AnonymousPipeClientStream(PipeDirection.In, toAgent.ClientSafePipeHandle);
        var toClient = new AnonymousPipeServerStream(PipeDirection.Out);
        var clientIn = new AnonymousPipeClientStream(PipeDirection.In, toClient.ClientSafePipeHandle);
        var agent = new RpcConnection(agentIn, toClient, RpcFramingKind.Lines)
        {
            RequestHandler = (method, _) => method == "initialize"
                ? new { protocolVersion, agentInfo = new { name = "fake", title = "Fake", version = "1" } }
                : throw new RpcException(AgentConnection.AuthRequiredCode, "Authentication required"),
        };
        lock (_agents)
        {
            _agents.Add(agent);
        }

        return new AcpClient(new RpcConnection(clientIn, toAgent, RpcFramingKind.Lines), new NoHost());
    }

    [Fact]
    public async Task Started_on_first_use_reused_then_stopped_when_idle_and_started_again()
    {
        using var connection = new AgentConnection(() => StartAgent(), "Atoll", "1", TimeSpan.FromMilliseconds(200));
        var stopped = new TaskCompletionSource<string?>();
        connection.Stopped += reason => stopped.TrySetResult(reason);

        var first = await connection.GetAsync().WaitAsync(Wait);
        var again = await connection.GetAsync().WaitAsync(Wait);

        Assert.Same(first, again);
        Assert.Equal("Fake", connection.Info!.Agent.Title);
        Assert.Null(await stopped.Task.WaitAsync(Wait)); // idle: no reason
        Assert.False(connection.IsRunning);

        var third = await connection.GetAsync().WaitAsync(Wait);
        Assert.NotSame(first, third);
        Assert.Equal(2, _starts);
    }

    [Fact]
    public async Task A_new_proxy_renews_the_agent_after_the_running_turn()
    {
        using var connection = new AgentConnection(() => StartAgent(), "Atoll", "1", TimeSpan.FromMinutes(10));
        connection.RenewWhenFree(); // nothing runs: nothing to do
        var first = await connection.GetAsync().WaitAsync(Wait);
        var stopped = new TaskCompletionSource<string?>();
        connection.Stopped += reason => stopped.TrySetResult(reason);

        using (connection.BeginTurn())
        {
            connection.RenewWhenFree();
            await Task.Delay(200);
            Assert.True(connection.IsRunning); // the answer is not cut off
        }

        Assert.Null(await stopped.Task.WaitAsync(Wait));
        Assert.NotSame(first, await connection.GetAsync().WaitAsync(Wait));
        await Task.Delay(200);
        Assert.True(connection.IsRunning); // the new one is not stale
        Assert.Equal(2, _starts);
    }

    [Fact]
    public async Task A_running_turn_keeps_the_agent_alive()
    {
        using var connection = new AgentConnection(() => StartAgent(), "Atoll", "1", TimeSpan.FromMilliseconds(100));
        await connection.GetAsync().WaitAsync(Wait);

        using (connection.BeginTurn())
        {
            await Task.Delay(400);
            Assert.True(connection.IsRunning);
        }

        await Task.Delay(400);
        Assert.False(connection.IsRunning);
    }

    [Fact]
    public async Task An_agent_that_goes_away_by_itself_is_reported()
    {
        using var connection = new AgentConnection(() => StartAgent(), "Atoll", "1", TimeSpan.FromMinutes(10));
        var stopped = new TaskCompletionSource<string?>();
        connection.Stopped += reason => stopped.TrySetResult(reason);
        await connection.GetAsync().WaitAsync(Wait);

        _agents[0].Dispose();

        Assert.Equal("the agent exited", await stopped.Task.WaitAsync(Wait));
        Assert.False(connection.IsRunning);
    }

    [Fact]
    public async Task Another_protocol_version_is_refused_and_sign_in_is_recognized()
    {
        using var old = new AgentConnection(() => StartAgent(protocolVersion: 2), "Atoll", "1", TimeSpan.FromMinutes(10));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => old.GetAsync().WaitAsync(Wait));
        Assert.Contains("version of the ACP protocol", error.Message);
        Assert.False(old.IsRunning);

        using var connection = new AgentConnection(() => StartAgent(), "Atoll", "1", TimeSpan.FromMinutes(10));
        var client = await connection.GetAsync().WaitAsync(Wait);
        var auth = await Assert.ThrowsAsync<RpcException>(() => client.NewSessionAsync(@"C:\p").WaitAsync(Wait));
        Assert.True(AgentConnection.IsAuthRequired(auth));
        Assert.False(AgentConnection.IsAuthRequired(new RpcException(RpcException.MethodNotFound, "x")));
    }

    private sealed class NoHost : IAcpClientHost
    {
        public Task<string?> RequestPermissionAsync(PermissionRequest request, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public Task<string> ReadTextFileAsync(string path, int? line, int? limit, CancellationToken cancellationToken) => Task.FromResult("");
        public Task WriteTextFileAsync(string path, string content, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

/// <summary>Changes the process-wide current folder: runs apart from the tests that go in parallel.</summary>
[CollectionDefinition(nameof(CurrentFolderTests), DisableParallelization = true)]
public sealed class CurrentFolderTests;

[Collection(nameof(CurrentFolderTests))]
public sealed class CodexLocatorPathTests
{
    [Fact]
    public void Relative_PATH_entries_are_not_searched()
    {
        var here = Path.Combine(Path.GetTempPath(), "atoll-rel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(here);
        var previous = Environment.CurrentDirectory;
        try
        {
            File.WriteAllText(Path.Combine(here, "codex.exe"), "");
            Environment.CurrentDirectory = here;

            Assert.Empty(CodexLocator.FindAll(Path.Combine(here, "no-home"), [".", "bin"], "win32-x64"));
        }
        finally
        {
            Environment.CurrentDirectory = previous;
            Directory.Delete(here, recursive: true);
        }
    }
}
