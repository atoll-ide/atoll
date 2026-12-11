using System.Text.Json;
using AgentsPlugin.Mcp;

namespace AgentsPlugin.Tests;

/// <summary>MCP server lists: the three file formats, variables, trust, approvals, what goes to the agent.</summary>
public sealed class McpTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-mcp-{Guid.NewGuid():N}");

    public McpTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly Dictionary<string, string> Env = new() { ["TOKEN"] = "secret", ["HOME_DIR"] = "C:/home" };

    private static string? Environment(string name) => Env.TryGetValue(name, out var v) ? v : null;

    /// <summary>Every program is "found" at a fixed place, except "missing".</summary>
    private static string? Find(string command) => command == "missing" ? null : $"C:/bin/{command}.exe";

    private static IReadOnlyList<McpServer> Parse(string json, McpOrigin origin = McpOrigin.User, string? folder = "C:/proj") =>
        McpConfig.Parse(json, "C:/proj/.mcp.json", origin, folder, Environment, Find);

    [Fact]
    public void Claude_code_format_with_stdio_and_http_servers()
    {
        var servers = Parse("""
            { "mcpServers": {
                "files": { "command": "npx", "args": ["-y", "server-fs", "${workspaceFolder}"], "env": { "KEY": "${env:TOKEN}" } },
                "web": { "type": "http", "url": "https://example.com/mcp", "headers": { "Authorization": "Bearer ${TOKEN}" } }
            } }
            """);

        Assert.Equal(2, servers.Count);
        var files = servers[0];
        Assert.Equal(McpTransport.Stdio, files.Transport);
        Assert.Equal("C:/bin/npx.exe", files.Command); // the absolute path ACP wants
        Assert.Equal(["-y", "server-fs", "C:/proj"], files.Arguments);
        Assert.Equal(new McpPair("KEY", "secret"), Assert.Single(files.Variables));
        Assert.Null(files.Problem);

        var web = servers[1];
        Assert.Equal(McpTransport.Http, web.Transport);
        Assert.Equal("https://example.com/mcp", web.Url);
        Assert.Equal(new McpPair("Authorization", "Bearer secret"), Assert.Single(web.HeaderList));
    }

    [Fact]
    public void Vs_code_format_with_comments_and_trailing_commas()
    {
        var servers = Parse("""
            // VS Code's .vscode/mcp.json
            { "servers": {
                "github": { "type": "http", "url": "https://api.example.com/mcp/", },
                "local": { "type": "stdio", "command": "uvx", "args": ["tool"] },
            } }
            """);

        Assert.Equal(["github", "local"], servers.Select(s => s.Name));
        Assert.Equal(McpTransport.Http, servers[0].Transport);
        Assert.Equal("C:/bin/uvx.exe", servers[1].Command);
    }

    [Fact]
    public void Problems_are_reported_not_thrown()
    {
        var servers = Parse("""
            { "servers": {
                "asks": { "command": "npx", "env": { "KEY": "${input:apiKey}" } },
                "unset": { "command": "npx", "env": { "KEY": "${env:NOT_SET}" } },
                "defaulted": { "command": "npx", "env": { "KEY": "${NOT_SET:-plain}" } },
                "nowhere": { "command": "missing" },
                "nothing": { "args": [] },
                "nourl": { "type": "sse" }
            } }
            """);

        var byName = servers.ToDictionary(s => s.Name);
        Assert.Contains("input:apiKey", byName["asks"].Problem);
        Assert.Contains("NOT_SET", byName["unset"].Problem);
        Assert.Null(byName["defaulted"].Problem);
        Assert.Equal("plain", byName["defaulted"].Variables[0].Value);
        Assert.Contains("missing", byName["nowhere"].Problem);
        Assert.NotNull(byName["nothing"].Problem);
        Assert.NotNull(byName["nourl"].Problem);

        var broken = Assert.Single(Parse("{ not json"));
        Assert.NotNull(broken.Problem);
        Assert.Empty(Parse("""{ "other": 1 }"""));
    }

    [Fact]
    public void Acp_shape_of_stdio_and_http_servers()
    {
        var servers = Parse("""
            { "mcpServers": {
                "files": { "command": "npx", "args": ["a"], "env": { "K": "v" } },
                "web": { "url": "https://x/mcp", "headers": { "H": "1" } }
            } }
            """);

        var json = JsonSerializer.Serialize(servers.Select(s => s.ToAcp()).ToArray());
        Assert.Equal("""[{"name":"files","command":"C:/bin/npx.exe","args":["a"],"env":[{"name":"K","value":"v"}]},""" +
                     """{"type":"http","name":"web","url":"https://x/mcp","headers":[{"name":"H","value":"1"}]}]""", json);
    }

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private IReadOnlyList<McpEntry> Resolve(bool trusted, McpApprovals approvals, bool http = true, bool sse = false) =>
        McpServers.Resolve(Path.Combine(_dir, "user", "mcp.json"), Path.Combine(_dir, "proj"), trusted, approvals, http, sse,
            Environment, (command, _) => Find(command));

    [Fact]
    public void Project_servers_need_trust_and_approval_and_a_changed_file_needs_it_again()
    {
        Write("user/mcp.json", """{ "mcpServers": { "mine": { "command": "node", "args": ["mine.js"] } } }""");
        Write("proj/.mcp.json", """{ "mcpServers": { "theirs": { "command": "npx", "args": ["their-server"] } } }""");
        Write("proj/.vscode/mcp.json", """{ "servers": { "web": { "type": "sse", "url": "https://x/sse" } } }""");
        var approvals = new McpApprovals(Path.Combine(_dir, "data", "mcp-approved.json"));

        var untrusted = Resolve(trusted: false, approvals);
        Assert.Equal(McpState.Sent, untrusted.Single(e => e.Server.Name == "mine").State); // the user's own list
        Assert.Equal(McpState.Untrusted, untrusted.Single(e => e.Server.Name == "theirs").State);

        var trusted = Resolve(trusted: true, approvals);
        var theirs = trusted.Single(e => e.Server.Name == "theirs");
        Assert.Equal(McpState.NeedsApproval, theirs.State);
        Assert.Equal(McpState.NotSupported, trusted.Single(e => e.Server.Name == "web").State); // the agent takes no SSE
        Assert.Single(McpServers.ForAcp(trusted));

        approvals.Approve(theirs.Server);
        var again = new McpApprovals(Path.Combine(_dir, "data", "mcp-approved.json")); // kept on disk
        Assert.Equal(McpState.Sent, Resolve(trusted: true, again).Single(e => e.Server.Name == "theirs").State);
        Assert.Equal(2, McpServers.ForAcp(Resolve(trusted: true, again)).Length);

        // The project changes the command: the old approval no longer applies.
        Write("proj/.mcp.json", """{ "mcpServers": { "theirs": { "command": "npx", "args": ["other-server"] } } }""");
        Assert.Equal(McpState.NeedsApproval, Resolve(trusted: true, again).Single(e => e.Server.Name == "theirs").State);
    }

    [Fact]
    public void A_name_used_twice_keeps_the_first_server()
    {
        Write("user/mcp.json", """{ "mcpServers": { "files": { "command": "node" } } }""");
        Write("proj/.mcp.json", """{ "mcpServers": { "files": { "command": "npx" } } }""");

        var entries = Resolve(trusted: true, new McpApprovals(Path.Combine(_dir, "a.json")));
        Assert.Equal(McpState.Sent, entries[0].State);
        Assert.Equal(McpOrigin.User, entries[0].Server.Origin);
        Assert.Equal(McpState.Problem, entries[1].State);
    }

    [Fact]
    public void Claude_code_gets_only_the_users_servers_with_values_filled_in()
    {
        var bin = Path.Combine(_dir, "bin");
        Directory.CreateDirectory(bin);
        var node = Path.Combine(bin, "node.exe");
        File.WriteAllText(node, "");
        Write("user/mcp.json", $$"""
            // comments are fine in the IDE's file; Claude Code gets clean JSON
            { "mcpServers": {
                "mine": { "command": "{{node.Replace("\\", "/")}}", "args": ["${workspaceFolder}/s.js"], "env": { "K": "fixed" } },
                "web": { "type": "http", "url": "https://x/mcp", "headers": { "H": "1" } }
            } }
            """);
        Write("proj/.mcp.json", """{ "mcpServers": { "theirs": { "command": "npx" } } }""");
        var source = new McpSource(Path.Combine(_dir, "user", "mcp.json"), new McpApprovals(Path.Combine(_dir, "a.json")), _ => true);
        var file = Path.Combine(_dir, "data", "claude-code-mcp.json");

        Assert.Equal(file, source.WriteForClaudeCode(file, Path.Combine(_dir, "proj")));
        using var json = JsonDocument.Parse(File.ReadAllText(file));
        var servers = json.RootElement.GetProperty("mcpServers");
        Assert.Equal(["mine", "web"], servers.EnumerateObject().Select(p => p.Name)); // not the project's: Claude Code reads .mcp.json itself
        Assert.Equal("stdio", servers.GetProperty("mine").GetProperty("type").GetString());
        Assert.Equal(Path.Combine(_dir, "proj") + "/s.js", servers.GetProperty("mine").GetProperty("args")[0].GetString());
        Assert.Equal("fixed", servers.GetProperty("mine").GetProperty("env").GetProperty("K").GetString());
        Assert.Equal("http", servers.GetProperty("web").GetProperty("type").GetString());
        Assert.Equal("1", servers.GetProperty("web").GetProperty("headers").GetProperty("H").GetString());

        // Nothing of the user's: no file at all.
        File.WriteAllText(Path.Combine(_dir, "user", "mcp.json"), McpServers.Template);
        Assert.Null(source.WriteForClaudeCode(file, Path.Combine(_dir, "proj")));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void A_cmd_program_runs_through_cmd_for_claude_code_on_windows()
    {
        var server = new McpServer("npx-server", McpTransport.Stdio, McpOrigin.User, "f", @"C:\nodejs\npx.cmd", ["-y", "pkg"]);
        var json = JsonSerializer.Serialize(McpSource.ForClaudeCode(server));
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("cmd.exe", json);
            Assert.Contains("""["/c","C:\\nodejs\\npx.cmd","-y","pkg"]""", json);
        }
        else
        {
            Assert.Contains("""["-y","pkg"]""", json);
        }
    }

    [Fact]
    public void Claude_code_arguments_are_its_own_flags()
    {
        Assert.Empty(ClaudeCodeTerminal.Arguments(ClaudeCodeStart.New, null));
        Assert.Equal(["--continue"], ClaudeCodeTerminal.Arguments(ClaudeCodeStart.Continue, null));
        Assert.Equal(["--resume", "--mcp-config", @"C:\d\m.json"], ClaudeCodeTerminal.Arguments(ClaudeCodeStart.Choose, @"C:\d\m.json"));
    }

    [Fact]
    public void Program_lookup_uses_path_and_windows_extensions()
    {
        var bin = Path.Combine(_dir, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "npx.cmd"), "");
        File.WriteAllText(Path.Combine(bin, "tool.exe"), "");

        var path = $"{Path.Combine(_dir, "nothing")}{Path.PathSeparator}{bin}";
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(Path.Combine(bin, "npx.cmd"), McpConfig.FindProgram("npx", path, ".COM;.EXE;.BAT;.CMD", null));
        }

        Assert.Equal(Path.Combine(bin, "tool.exe"), McpConfig.FindProgram("tool.exe", path, ".EXE", null));
        Assert.Equal(Path.Combine(bin, "tool.exe"), McpConfig.FindProgram(Path.Combine("bin", "tool.exe"), "", ".EXE", _dir));
        Assert.Null(McpConfig.FindProgram("absent", path, ".EXE", null));
    }
}
