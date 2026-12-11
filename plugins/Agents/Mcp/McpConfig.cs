using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Atoll.Core.Localization;

namespace AgentsPlugin.Mcp;

public enum McpTransport
{
    Stdio,
    Http,
    Sse,
}

/// <summary>Where a server is described: the user's own list (trusted) or a file in the project (needs approval).</summary>
public enum McpOrigin
{
    User,
    Project,
}

/// <summary>A name and a value: an environment variable of a stdio server, a header of an HTTP one.</summary>
public sealed record McpPair(string Name, string Value);

/// <summary>
/// One MCP server for the agent, as ACP passes it in session/new and session/load. <see cref="Problem"/> says why
/// it cannot be passed as it is (an unknown variable, a program that is not found); such a server is shown, not sent.
/// </summary>
public sealed record McpServer(
    string Name,
    McpTransport Transport,
    McpOrigin Origin,
    string SourceFile,
    string? Command = null,
    IReadOnlyList<string>? Args = null,
    IReadOnlyList<McpPair>? Env = null,
    string? Url = null,
    IReadOnlyList<McpPair>? Headers = null,
    string? Problem = null)
{
    public IReadOnlyList<string> Arguments => Args ?? [];
    public IReadOnlyList<McpPair> Variables => Env ?? [];
    public IReadOnlyList<McpPair> HeaderList => Headers ?? [];

    /// <summary>
    /// What the user approves for a project's server: where it comes from, what is run (or called) and the names
    /// (not the values) of what it gets. A change in the file changes it, and the approval no longer applies.
    /// </summary>
    public string Fingerprint
    {
        get
        {
            var text = string.Join("\n", new[]
            {
                SourceFile.ToLowerInvariant(), Name, Transport.ToString(), Command ?? "", string.Join("\u0001", Arguments), Url ?? "",
                string.Join(",", Variables.Select(v => v.Name)), string.Join(",", HeaderList.Select(h => h.Name)),
            });
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        }
    }

    /// <summary>The server as ACP wants it: stdio — name, command, args, env as name/value pairs; http/sse — type, name, url, headers.</summary>
    public object ToAcp() => Transport == McpTransport.Stdio
        ? new
        {
            name = Name,
            command = Command ?? "",
            args = Arguments,
            env = Variables.Select(v => new { name = v.Name, value = v.Value }).ToArray(),
        }
        : new
        {
            type = Transport == McpTransport.Http ? "http" : "sse",
            name = Name,
            url = Url ?? "",
            headers = HeaderList.Select(h => new { name = h.Name, value = h.Value }).ToArray(),
        };
}

/// <summary>
/// Reads MCP server lists in the formats that are already around: Claude Code's <c>.mcp.json</c> and the IDE's own
/// <c>mcp.json</c> (<c>"mcpServers": { name: { … } }</c>), VS Code's <c>.vscode/mcp.json</c> (<c>"servers"</c>, may have
/// comments). Variables: <c>${env:NAME}</c>, <c>${workspaceFolder}</c> (also Claude Code's <c>${NAME}</c>);
/// VS Code's <c>${input:…}</c> asks the user in VS Code — not supported here, the server gets a problem.
/// </summary>
public static class McpConfig
{
    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static readonly Regex Variable = new(@"\$\{(?:(?<kind>env|input):)?(?<name>[^}]+)\}", RegexOptions.CultureInvariant);

    /// <summary>The servers of one file; a broken file gives one entry with the error instead of an exception.</summary>
    public static IReadOnlyList<McpServer> Parse(string json, string sourceFile, McpOrigin origin, string? workspaceFolder,
        Func<string, string?> environment, Func<string, string?> findProgram)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, Options);
        }
        catch (JsonException ex)
        {
            return [new McpServer(Path.GetFileName(sourceFile), McpTransport.Stdio, origin, sourceFile,
                Problem: L.T("agents.mcp.badJson", "the file is not valid JSON: {0}", ex.Message))];
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            var servers = root.TryGetProperty("mcpServers", out var claude) ? claude
                : root.TryGetProperty("servers", out var vsCode) ? vsCode
                : default;
            if (servers.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            var list = new List<McpServer>();
            foreach (var entry in servers.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.Object)
                {
                    list.Add(Server(entry.Name, entry.Value, sourceFile, origin, workspaceFolder, environment, findProgram));
                }
            }

            return list;
        }
    }

    private static McpServer Server(string name, JsonElement e, string sourceFile, McpOrigin origin, string? workspaceFolder,
        Func<string, string?> environment, Func<string, string?> findProgram)
    {
        var problems = new List<string>();
        string Expand(string text) => Variable.Replace(text, m =>
        {
            var kind = m.Groups["kind"].Value;
            var variable = m.Groups["name"].Value;
            if (kind == "input")
            {
                problems.Add(L.T("agents.mcp.input", "${{input:{0}}} asks for a value in VS Code — put the value or ${{env:NAME}} instead", variable));
                return m.Value;
            }

            if (kind.Length == 0 && variable is "workspaceFolder" or "workspaceRoot")
            {
                if (workspaceFolder is null)
                {
                    problems.Add(L.T("agents.mcp.noWorkspace", "${workspaceFolder} needs an open folder"));
                    return m.Value;
                }

                return workspaceFolder;
            }

            // ${env:NAME}, and Claude Code's ${NAME} (with an optional ":-default").
            var (key, fallback) = kind.Length == 0 && variable.IndexOf(":-", StringComparison.Ordinal) is var dash and >= 0
                ? (variable[..dash], variable[(dash + 2)..])
                : (variable, (string?)null);
            if (environment(key) is { } value)
            {
                return value;
            }

            if (fallback is not null)
            {
                return fallback;
            }

            problems.Add(L.T("agents.mcp.noVariable", "the environment variable {0} is not set", key));
            return m.Value;
        });

        IReadOnlyList<McpPair> Pairs(string property) =>
            e.TryGetProperty(property, out var map) && map.ValueKind == JsonValueKind.Object
                ? map.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String)
                    .Select(p => new McpPair(p.Name, Expand(p.Value.GetString()!))).ToList()
                : [];

        var type = e.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : null;
        var url = e.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        var transport = type switch
        {
            "http" or "streamable-http" or "streamableHttp" => McpTransport.Http,
            "sse" => McpTransport.Sse,
            "stdio" => McpTransport.Stdio,
            _ => url is not null ? McpTransport.Http : McpTransport.Stdio,
        };

        if (transport != McpTransport.Stdio)
        {
            if (url is null)
            {
                problems.Add(L.T("agents.mcp.noUrl", "no \"url\""));
            }

            var headers = Pairs("headers");
            return new McpServer(name, transport, origin, sourceFile, Url: url is null ? null : Expand(url), Headers: headers,
                Problem: problems.Count > 0 ? string.Join("; ", problems.Distinct()) : null);
        }

        var command = e.TryGetProperty("command", out var c) && c.ValueKind == JsonValueKind.String ? Expand(c.GetString()!) : null;
        var args = e.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => Expand(x.GetString()!)).ToList()
            : new List<string>();
        var env = Pairs("env");
        string? program = null;
        if (string.IsNullOrWhiteSpace(command))
        {
            problems.Add(L.T("agents.mcp.noCommand", "no \"command\""));
        }
        else
        {
            // ACP wants the program's absolute path; configs usually say "npx" or "uvx".
            program = findProgram(command);
            if (program is null)
            {
                problems.Add(L.T("agents.mcp.notFound", "the program “{0}” is not found", command));
            }
        }

        return new McpServer(name, McpTransport.Stdio, origin, sourceFile, program ?? command, args, env,
            Problem: problems.Count > 0 ? string.Join("; ", problems.Distinct()) : null);
    }

    /// <summary>
    /// The absolute path of a program: as given when it is a path, else looked up in PATH with the system's
    /// extensions (npx → npx.cmd). Null when it is not there.
    /// </summary>
    public static string? FindProgram(string command, string? path, string? pathExt, string? baseFolder)
    {
        static bool IsFile(string p) => File.Exists(p);
        var extensions = OperatingSystem.IsWindows()
            ? (pathExt ?? ".COM;.EXE;.BAT;.CMD").ToLowerInvariant().Split(';', StringSplitOptions.RemoveEmptyEntries)
            : [];
        string? WithExtension(string candidate)
        {
            if (Path.HasExtension(candidate) && IsFile(candidate))
            {
                return Path.GetFullPath(candidate);
            }

            foreach (var ext in extensions)
            {
                if (IsFile(candidate + ext))
                {
                    return Path.GetFullPath(candidate + ext);
                }
            }

            return !OperatingSystem.IsWindows() && IsFile(candidate) ? Path.GetFullPath(candidate) : null;
        }

        if (command.Contains('/') || command.Contains('\\'))
        {
            var full = Path.IsPathRooted(command) || baseFolder is null ? command : Path.Combine(baseFolder, command);
            return WithExtension(full);
        }

        foreach (var folder in (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (WithExtension(Path.Combine(folder.Trim('"'), command)) is { } found)
                {
                    return found;
                }
            }
            catch (ArgumentException)
            {
                // A broken PATH entry: skipped.
            }
        }

        return null;
    }
}
