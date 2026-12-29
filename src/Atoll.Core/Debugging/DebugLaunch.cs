using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;
using Atoll.Core.Running;

namespace Atoll.Core.Debugging;

/// <summary>How to start a debug adapter process: program, arguments, environment, all filled in.</summary>
public sealed record DebugAdapterCommand(string Program, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> Environment);

/// <summary>Prepares a debugging session: the launch configuration with its placeholders filled in, and the adapter's command.</summary>
public static class DebugLaunch
{
    /// <summary>Whether the adapter runs on ${node} (the IDE's Node.js, else the one on PATH).</summary>
    public static bool RunsOnNode(DebuggerContribution debugger) =>
        debugger.Command.Contains("${node}", StringComparison.Ordinal) || debugger.Args.Any(a => a.Contains("${node}", StringComparison.Ordinal));

    /// <summary>
    /// Whether the debugger names the IDE's copy of <paramref name="toolId"/> (${toolDir:id}): then only that copy will
    /// do. A tool it only runs by name (dotnet for the build) may be the one the machine has.
    /// </summary>
    public static bool NeedsToolFolder(DebuggerContribution debugger, string toolId)
    {
        var placeholder = "${toolDir:" + toolId + "}";
        return new[] { debugger.Command, debugger.PreparedProgram }
            .Concat(debugger.Args)
            .Concat(debugger.Env.Values)
            .Concat(debugger.Prepare.SelectMany(p => p.Args.Prepend(p.Command)))
            .Any(text => text.Contains(placeholder, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The full path of a program in a folder of PATH, or null.</summary>
    public static string? FindOnPath(string fileName, string? path = null)
    {
        foreach (var folder in (path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(folder.Trim().Trim('"'), fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // a broken entry of PATH
            }
        }

        return null;
    }

    /// <summary>
    /// The configuration that debugs a script of package.json, as VS Code writes it: the debugger starts the package
    /// manager and follows it into the program. The rest (console, skipFiles) is as for a file.
    /// </summary>
    /// <param name="program">The package manager's full path: a bare name could be picked up from the project's folder (S9).</param>
    public static JsonObject ScriptConfiguration(DebuggerContribution debugger, PackageScript script, string program)
    {
        var configuration = debugger.FileConfiguration() ?? new JsonObject { ["request"] = "launch" };
        configuration.Remove("program");
        configuration["runtimeExecutable"] = program;
        configuration["runtimeArgs"] = new JsonArray("run", script.Name);
        configuration["cwd"] = script.Folder;
        // Source maps of the project only, VS Code's default: npm's own code names maps it does not ship, and the console
        // would fill with warnings about them. Vite runs vite.config from a copy in node_modules/.vite-temp: without its
        // map no breakpoint of the config works.
        configuration["resolveSourceMapLocations"] ??= new JsonArray(script.InstallFolder.Replace('\\', '/').TrimEnd('/') + "/**", "!**/node_modules/**", "**/node_modules/.vite-temp/**");
        return configuration;
    }

    /// <summary>
    /// The address of an "attach" configuration: "connect": { "host", "port" } or "host" and "port" at the top
    /// (the older form); the host defaults to localhost. Null without a port, or for "launch".
    /// </summary>
    public static (string Host, int Port)? AttachAddress(JsonObject configuration)
    {
        if ((string?)configuration["request"] != "attach")
        {
            return null;
        }

        var holder = configuration["connect"] as JsonObject ?? configuration;
        var port = holder["port"] switch
        {
            JsonValue v when v.TryGetValue<int>(out var number) => number,
            JsonValue v when v.TryGetValue<string>(out var text) && int.TryParse(text, out var parsed) => parsed,
            _ => 0,
        };
        if (port is <= 0 or > 65535)
        {
            return null;
        }

        var host = holder["host"] is JsonValue h && h.TryGetValue<string>(out var name) && name.Trim().Length > 0 ? name.Trim() : "localhost";
        return (host, port);
    }

    /// <summary>
    /// A copy of <paramref name="configuration"/> with ${file}, ${workspaceFolder}, ${env:NAME} and the other
    /// run placeholders (<see cref="RunVariables"/>) filled in, in every string, however deep. Placeholders the IDE
    /// does not know stay as they are: they are the adapter's (php-debug fills in ${port}).
    /// </summary>
    public static JsonObject Expand(JsonObject configuration, RunContext context) =>
        (JsonObject)ExpandNode(configuration, context)!;

    /// <summary>Whether a default the configuration lacks asks for ${dataDir}; never for "attach": that browser has its own profile.</summary>
    public static bool NeedsDataFolder(DebuggerContribution debugger, JsonObject configuration) =>
        (string?)configuration["request"] != "attach" && debugger.Defaults.Any(d => !configuration.ContainsKey(d.Key) && d.Value?.ToJsonString().Contains("${dataDir}", StringComparison.Ordinal) == true);

    /// <summary>
    /// Adds the debugger's <see cref="DebuggerContribution.Defaults"/> for keys <paramref name="configuration"/> does
    /// not have. Without an open folder those that name ${workspaceFolder} are left out: the adapter has its own.
    /// An alias in "type" becomes the debugger's own type: js-debug knows "pwa-chrome", not VS Code's "chrome".
    /// </summary>
    public static void ApplyDefaults(DebuggerContribution debugger, JsonObject configuration, string? workspaceFolder, string? dataFolder)
    {
        configuration["type"] = debugger.Type;
        foreach (var (key, value) in debugger.Defaults)
        {
            if (configuration.ContainsKey(key) || value is null)
            {
                continue;
            }

            var json = value.ToJsonString();
            if ((workspaceFolder is null && json.Contains("${workspaceFolder}", StringComparison.Ordinal))
                || (dataFolder is null && json.Contains("${dataDir}", StringComparison.Ordinal)))
            {
                continue;
            }

            configuration[key] = value is JsonValue text && text.TryGetValue<string>(out var s)
                ? s.Replace("${dataDir}", dataFolder, StringComparison.Ordinal)
                : value.DeepClone();
        }
    }

    /// <summary>
    /// The folder for ${dataDir}: <paramref name="folder"/>, or "folder-2", "folder-3"… while a browser of another IDE
    /// window still uses it — a second browser on the same profile would only hand its page over to the first and quit.
    /// The first one gets a moment: after a restart the old browser may still be closing.
    /// </summary>
    public static async Task<string> FreeDataFolderAsync(string folder, TimeSpan? patience = null, CancellationToken cancellationToken = default)
    {
        var until = DateTime.UtcNow + (patience ?? TimeSpan.FromSeconds(3));
        while (IsInUse(folder) && DateTime.UtcNow < until)
        {
            await Task.Delay(100, cancellationToken);
        }

        var free = folder;
        for (var number = 2; number < 20 && IsInUse(free); number++)
        {
            free = $"{folder}-{number}";
        }

        return free;
    }

    /// <summary>Chrome and Edge on Windows keep the file "lockfile" of their profile open while they run.</summary>
    private static bool IsInUse(string folder)
    {
        try
        {
            using var _ = new FileStream(Path.Combine(folder, "lockfile"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>"launch" or "attach" from the configuration; anything else is an error for the user.</summary>
    public static string RequestOf(JsonObject configuration) =>
        (configuration["request"] as JsonValue)?.TryGetValue<string>(out var request) == true && request is "launch" or "attach"
            ? request
            : throw new RunException(L.T("debug.badRequest", "the configuration's \"request\" must be \"launch\" or \"attach\""));

    /// <summary>
    /// The adapter's command: ${pluginDir} is the plugin's folder, ${toolDir:id} the folder of an installed
    /// tool (<paramref name="toolDir"/> answers, null: not installed); <paramref name="variables"/> fills in
    /// others, e.g. ${port} of a <see cref="DebuggerContribution.Server"/> and ${node}.
    /// </summary>
    public static DebugAdapterCommand AdapterCommand(DebuggerContribution debugger, Func<string, string?> toolDir,
        IReadOnlyDictionary<string, string>? variables = null)
    {
        string Fill(string text)
        {
            var result = text.Replace("${pluginDir}", debugger.PluginFolder, StringComparison.Ordinal);
            foreach (var (name, value) in variables ?? new Dictionary<string, string>())
            {
                result = result.Replace("${" + name + "}", value, StringComparison.Ordinal);
            }

            var start = result.IndexOf("${toolDir:", StringComparison.Ordinal);
            while (start >= 0)
            {
                var end = result.IndexOf('}', start);
                if (end < 0)
                {
                    break;
                }

                var id = result[(start + "${toolDir:".Length)..end];
                var folder = toolDir(id) ?? throw new RunException(L.T("debug.toolMissing", "the debugger needs “{0}”, which is not installed", id));
                result = result[..start] + folder + result[(end + 1)..];
                start = result.IndexOf("${toolDir:", start + folder.Length, StringComparison.Ordinal);
            }

            return result;
        }

        var program = Fill(debugger.Command);
        if (program.Contains('/') || program.Contains('\\'))
        {
            program = Path.GetFullPath(program);
        }

        return new DebugAdapterCommand(program, debugger.Args.Select(Fill).ToList(),
            debugger.Env.ToDictionary(e => e.Key, e => Fill(e.Value), StringComparer.OrdinalIgnoreCase));
    }

    private static JsonNode? ExpandNode(JsonNode? node, RunContext context) => node switch
    {
        JsonObject obj => new JsonObject(obj.Select(p => KeyValuePair.Create(p.Key, ExpandNode(p.Value, context)))),
        JsonArray array => new JsonArray(array.Select(item => ExpandNode(item, context)).ToArray()),
        JsonValue value when value.GetValueKind() == JsonValueKind.String => JsonValue.Create(RunVariables.Expand(value.GetValue<string>(), context, keepUnknown: true)),
        null => null,
        _ => node.DeepClone(),
    };
}
