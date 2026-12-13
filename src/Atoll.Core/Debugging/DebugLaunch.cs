using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Atoll.Core.Localization;
using Atoll.Core.Running;

namespace Atoll.Core.Debugging;

/// <summary>How to start a debug adapter process: program, arguments, environment, all filled in.</summary>
public sealed record DebugAdapterCommand(string Program, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> Environment);

/// <summary>Prepares a debugging session: the launch configuration with its placeholders filled in, and the adapter's command.</summary>
public static class DebugLaunch
{
    /// <summary>
    /// A copy of <paramref name="configuration"/> with ${file}, ${workspaceFolder}, ${env:NAME} and the other
    /// run placeholders (<see cref="RunVariables"/>) filled in, in every string, however deep.
    /// </summary>
    public static JsonObject Expand(JsonObject configuration, RunContext context) =>
        (JsonObject)ExpandNode(configuration, context)!;

    /// <summary>"launch" or "attach" from the configuration; anything else is an error for the user.</summary>
    public static string RequestOf(JsonObject configuration) =>
        (configuration["request"] as JsonValue)?.TryGetValue<string>(out var request) == true && request is "launch" or "attach"
            ? request
            : throw new RunException(L.T("debug.badRequest", "the configuration's \"request\" must be \"launch\" or \"attach\""));

    /// <summary>
    /// The adapter's command: ${pluginDir} is the plugin's folder, ${toolDir:id} the folder of an installed
    /// tool (<paramref name="toolDir"/> answers, null: not installed).
    /// </summary>
    public static DebugAdapterCommand AdapterCommand(DebuggerContribution debugger, Func<string, string?> toolDir)
    {
        string Fill(string text)
        {
            var result = text.Replace("${pluginDir}", debugger.PluginFolder, StringComparison.Ordinal);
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
        JsonValue value when value.GetValueKind() == JsonValueKind.String => JsonValue.Create(RunVariables.Expand(value.GetValue<string>(), context)),
        null => null,
        _ => node.DeepClone(),
    };
}
