using System;
using System.Collections.Generic;
using System.IO;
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
