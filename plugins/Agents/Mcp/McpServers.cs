using System;
using Atoll.Core.Settings;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Atoll.Core.Localization;

namespace AgentsPlugin.Mcp;

/// <summary>What happens to a server when a chat starts.</summary>
public enum McpState
{
    /// <summary>Passed to the agent.</summary>
    Sent,

    /// <summary>From the project: waits for the user's approval of its exact command.</summary>
    NeedsApproval,

    /// <summary>From a folder that is not trusted: never passed (docs/SECURITY.md, folder trust).</summary>
    Untrusted,

    /// <summary>A transport the agent did not say it supports (HTTP, SSE).</summary>
    NotSupported,

    /// <summary>Cannot be passed as described: <see cref="McpEntry.Reason"/>.</summary>
    Problem,
}

public sealed record McpEntry(McpServer Server, McpState State, string? Reason = null);

/// <summary>
/// The approved project servers (their <see cref="McpServer.Fingerprint"/>), kept in the plugin's data folder.
/// Unreadable or missing — nothing is approved.
/// </summary>
public sealed class McpApprovals
{
    private readonly SharedJson _shared;
    private readonly HashSet<string> _approved;

    public McpApprovals(string file)
    {
        _approved = Load(file);
        _shared = new SharedJson(file) { Known = Approved() };
    }

    private JsonNode Approved() => JsonSerializer.SerializeToNode(_approved.Order(StringComparer.Ordinal).ToList())!;

    public bool IsApproved(McpServer server) => _approved.Contains(server.Fingerprint);

    public void Approve(McpServer server)
    {
        if (_approved.Add(server.Fingerprint))
        {
            Save();
        }
    }

    public void Revoke(McpServer server)
    {
        if (_approved.Remove(server.Fingerprint))
        {
            Save();
        }
    }

    private static HashSet<string> Load(string file)
    {
        try
        {
            return File.Exists(file)
                ? new HashSet<string>(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file)) ?? [], StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    private void Save()
    {
        _shared.Save(Approved()); // what another window approved or revoked stays so
    }
}

/// <summary>
/// The MCP servers a chat starts with: the user's own list, then the project's <c>.mcp.json</c> and
/// <c>.vscode/mcp.json</c>. The user's servers are theirs and go as they are; a project's servers are programs from
/// someone else's folder, so they go only in a trusted folder and after the user approved exactly them.
/// </summary>
public static class McpServers
{
    /// <summary>The project's files, in the order they are read.</summary>
    public static readonly string[] ProjectFiles = [".mcp.json", Path.Combine(".vscode", "mcp.json")];

    /// <summary>A new user list: empty, with examples of both kinds in comments (the file may have comments).</summary>
    public const string Template = """
        {
          // MCP servers for the agents, the same format as Claude Code's .mcp.json. Examples:
          //   "files": { "command": "npx", "args": ["-y", "@modelcontextprotocol/server-filesystem", "C:/data"] },
          //   "service": { "type": "http", "url": "https://example.com/mcp", "headers": { "Authorization": "Bearer ${env:SERVICE_TOKEN}" } }
          // ${env:NAME} takes the value from an environment variable, so keys need not be written here.
          // A change applies to the next chat.
          "mcpServers": {
          }
        }
        """;

    public static IReadOnlyList<McpEntry> Resolve(string userFile, string? projectFolder, bool trusted, McpApprovals approvals,
        bool http, bool sse, Func<string, string?> environment, Func<string, string?, string?> findProgram)
    {
        var servers = new List<McpServer>();
        void Read(string file, McpOrigin origin)
        {
            string text;
            try
            {
                if (!File.Exists(file))
                {
                    return;
                }

                text = File.ReadAllText(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;
            }

            servers.AddRange(McpConfig.Parse(text, file, origin, projectFolder, environment, command => findProgram(command, projectFolder)));
        }

        Read(userFile, McpOrigin.User);
        if (projectFolder is not null)
        {
            foreach (var file in ProjectFiles)
            {
                Read(Path.Combine(projectFolder, file), McpOrigin.Project);
            }
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<McpEntry>();
        foreach (var server in servers)
        {
            // An agent tells servers apart by name: the first one with a name wins (the user's list comes first).
            if (!names.Add(server.Name))
            {
                entries.Add(new McpEntry(server, McpState.Problem, L.T("agents.mcp.duplicate", "another server already has the name “{0}”", server.Name)));
                continue;
            }

            entries.Add(State(server, trusted, approvals, http, sse));
        }

        return entries;
    }

    private static McpEntry State(McpServer server, bool trusted, McpApprovals approvals, bool http, bool sse)
    {
        if (server.Origin == McpOrigin.Project && !trusted)
        {
            return new McpEntry(server, McpState.Untrusted, L.T("agents.mcp.untrusted", "the folder is not trusted"));
        }

        if (server.Problem is { } problem)
        {
            return new McpEntry(server, McpState.Problem, problem);
        }

        if ((server.Transport == McpTransport.Http && !http) || (server.Transport == McpTransport.Sse && !sse))
        {
            return new McpEntry(server, McpState.NotSupported,
                L.T("agents.mcp.transport", "the agent does not take {0} servers", server.Transport == McpTransport.Http ? "HTTP" : "SSE"));
        }

        if (server.Origin == McpOrigin.Project && !approvals.IsApproved(server))
        {
            return new McpEntry(server, McpState.NeedsApproval, L.T("agents.mcp.needsApproval", "from the project: waits for your approval"));
        }

        return new McpEntry(server, McpState.Sent);
    }

    /// <summary>What goes into session/new and session/load: the servers that are passed, in ACP's shape.</summary>
    public static object[] ForAcp(IEnumerable<McpEntry> entries) =>
        entries.Where(e => e.State == McpState.Sent).Select(e => e.Server.ToAcp()).ToArray();
}
