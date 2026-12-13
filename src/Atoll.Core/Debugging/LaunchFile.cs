using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Atoll.Core.Localization;
using Atoll.Core.Running;

namespace Atoll.Core.Debugging;

/// <summary>A debug configuration of the project: its name, the debugger type and the whole object sent to the debugger.</summary>
public sealed record LaunchConfiguration(string Name, string Type, JsonObject Body)
{
    public bool IsAttach => (string?)Body["request"] == "attach";
}

/// <summary>
/// .ide/launch.json: the project's debug configurations in the format of VS Code's launch.json (comments and
/// trailing commas allowed), so the examples from a debugger's documentation can be pasted as they are.
/// </summary>
public static class LaunchFile
{
    private static readonly JsonDocumentOptions Options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string PathOf(string workspaceFolder) => Path.Combine(workspaceFolder, ".ide", "launch.json");

    /// <summary>
    /// The configurations of the project: no file is an empty list; broken JSON throws <see cref="RunException"/>
    /// with where; an entry without a name, type or request is skipped; of two with one name the first counts.
    /// </summary>
    public static IReadOnlyList<LaunchConfiguration> Load(string workspaceFolder)
    {
        var path = PathOf(workspaceFolder);
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : Array.Empty<LaunchConfiguration>();
    }

    public static IReadOnlyList<LaunchConfiguration> Parse(string text)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text, documentOptions: Options);
        }
        catch (JsonException ex)
        {
            var where = ex.LineNumber is { } line ? L.T("run.jsonLine", ", line {0}", line + 1) : "";
            throw new RunException($".ide/launch.json{where}: {ex.Message.Split('.')[0]}");
        }

        if (root is not JsonObject { } file || file["configurations"] is not JsonArray list)
        {
            return Array.Empty<LaunchConfiguration>();
        }

        var result = new List<LaunchConfiguration>();
        foreach (var item in list.OfType<JsonObject>())
        {
            var name = Text(item, "name");
            var type = Text(item, "type");
            var request = Text(item, "request");
            if (name is null || type is null || request is not ("launch" or "attach")
                || result.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            result.Add(new LaunchConfiguration(name, type, (JsonObject)item.DeepClone()));
        }

        return result;
    }

    private static string? Text(JsonObject item, string key) =>
        item[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.Trim().Length > 0 ? text.Trim() : null;

    /// <summary>
    /// What "Edit Debug Configurations…" puts into a new .ide/launch.json: the starting configurations of the
    /// enabled debuggers, the one of the current file's language first.
    /// </summary>
    public static string Template(IEnumerable<DebuggerContribution> debuggers, string? languageId)
    {
        var ordered = debuggers.OrderBy(d => languageId is not null && d.Debugs(languageId) ? 0 : 1).ToList();
        var configurations = new JsonArray();
        foreach (var debugger in ordered)
        {
            foreach (var configuration in debugger.InitialConfigurations)
            {
                var copy = (JsonObject)configuration.DeepClone();
                copy["type"] ??= debugger.Type;
                copy["name"] ??= $"{debugger.DisplayName}: {(string?)copy["request"]}";
                configurations.Add(copy);
            }
        }

        var body = new JsonObject { ["version"] = "0.2.0", ["configurations"] = configurations }
            .ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var header = new StringBuilder()
            .Append("// Debug configurations, in the format of VS Code's launch.json: a debugger's examples can be pasted as they are.\n")
            .Append("// Choose one in the list next to ▶; F5 debugs it, Ctrl+F5 runs it without debugging.\n")
            .Append("// Placeholders: ${file}, ${fileDirname}, ${fileBasename}, ${fileBasenameNoExtension}, ${workspaceFolder}, ${env:NAME}.\n")
            .ToString();
        return header + body.Replace("\r\n", "\n") + "\n";
    }
}
