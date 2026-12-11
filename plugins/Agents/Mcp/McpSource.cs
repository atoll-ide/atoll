using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentsPlugin.Acp;

namespace AgentsPlugin.Mcp;

/// <summary>
/// The MCP servers of the IDE for a chat: the user's list (<see cref="UserFile"/>), the open folder's files,
/// the approvals, the folder's trust. Read anew at every session start, so an edited file applies to the next chat.
/// </summary>
public sealed class McpSource
{
    private readonly Func<string, bool> _isTrusted;

    public McpSource(string userFile, McpApprovals approvals, Func<string, bool> isTrusted)
    {
        UserFile = userFile;
        Approvals = approvals;
        _isTrusted = isTrusted;
    }

    /// <summary>The user's own list: <c>%APPDATA%\Atoll\mcp.json</c>.</summary>
    public string UserFile { get; }

    public McpApprovals Approvals { get; }

    /// <summary>Every server with what happens to it, for the agent described by <paramref name="agent"/> (null: not started yet).</summary>
    public IReadOnlyList<McpEntry> Entries(string? folder, InitializeResult? agent) =>
        McpServers.Resolve(UserFile, folder, folder is not null && _isTrusted(folder), Approvals,
            // Before the agent has started its answer is unknown: HTTP is what new agents take (ACP says they SHOULD),
            // so it is shown as given; the session start asks the real answer.
            agent?.McpHttp ?? true, agent?.McpSse == true,
            Environment.GetEnvironmentVariable,
            (command, baseFolder) => McpConfig.FindProgram(command, Environment.GetEnvironmentVariable("PATH"),
                Environment.GetEnvironmentVariable("PATHEXT"), baseFolder));

    /// <summary>What session/new and session/load get.</summary>
    public object[] ForSession(string folder, InitializeResult? agent) => McpServers.ForAcp(Entries(folder, agent));

    /// <summary>
    /// The user's own servers for Claude Code in a terminal tab, written to <paramref name="file"/> in the shape of its
    /// --mcp-config (<c>{"mcpServers": {name: {"type", …}}}</c>, code.claude.com/docs/en/mcp) with the values filled in
    /// (whether Claude Code expands variables in such a file is not documented). The project's .mcp.json is not
    /// included: Claude Code reads it and asks about it itself. Null (and no file) when there is nothing to pass.
    /// </summary>
    public string? WriteForClaudeCode(string file, string folder)
    {
        var servers = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (var entry in McpServers.Resolve(UserFile, folder, trusted: true, Approvals, http: true, sse: true,
                     Environment.GetEnvironmentVariable,
                     (command, baseFolder) => McpConfig.FindProgram(command, Environment.GetEnvironmentVariable("PATH"),
                         Environment.GetEnvironmentVariable("PATHEXT"), baseFolder)))
        {
            if (entry.Server.Origin == McpOrigin.User && entry.State == McpState.Sent)
            {
                servers[entry.Server.Name] = ForClaudeCode(entry.Server);
            }
        }

        if (servers.Count == 0)
        {
            DeleteQuietly(file);
            return null;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(new { mcpServers = servers }));
        return file;
    }

    /// <summary>One server as Claude Code wants it. A .cmd/.bat program (npx) runs through cmd /c: Windows does not start those directly.</summary>
    internal static object ForClaudeCode(McpServer server)
    {
        if (server.Transport != McpTransport.Stdio)
        {
            return new
            {
                type = server.Transport == McpTransport.Http ? "http" : "sse",
                url = server.Url ?? "",
                headers = server.HeaderList.ToDictionary(h => h.Name, h => h.Value),
            };
        }

        var command = server.Command ?? "";
        var args = server.Arguments.ToList();
        if (OperatingSystem.IsWindows() && Path.GetExtension(command).ToLowerInvariant() is ".cmd" or ".bat")
        {
            args.InsertRange(0, ["/c", command]);
            command = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        }

        return new { type = "stdio", command, args, env = server.Variables.ToDictionary(v => v.Name, v => v.Value) };
    }

    /// <summary>Removes the file written for Claude Code (it holds the filled-in values) once it is not needed.</summary>
    public static void DeleteQuietly(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // In use or locked: written over at the next start.
        }
    }

    /// <summary>Creates the user's list from the template when there is none yet; returns its path.</summary>
    public string EnsureUserFile()
    {
        if (!File.Exists(UserFile))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(UserFile)!);
            File.WriteAllText(UserFile, McpServers.Template.Replace("\n", Environment.NewLine));
        }

        return UserFile;
    }
}
