using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace AgentsPlugin.Acp;

/// <summary>
/// Reads ACP messages from JSON. Lenient: a missing or odd field gives a default instead of an error, so
/// an agent newer than the IDE (extra fields, new update kinds) still works for what the IDE understands.
/// </summary>
internal static class AcpParser
{
    public static InitializeResult Initialize(JsonElement result)
    {
        var info = Get(result, "agentInfo");
        var capabilities = Get(result, "agentCapabilities");
        var prompt = Get(capabilities, "promptCapabilities");
        return new InitializeResult(
            Get(result, "protocolVersion") is { ValueKind: JsonValueKind.Number } version ? version.GetInt32() : 0,
            new AgentInfo(Str(info, "name") ?? "", Str(info, "title") ?? Str(info, "name") ?? "", Str(info, "version") ?? ""),
            Array(result, "authMethods").Select(AuthMethodOf).ToList(),
            Bool(capabilities, "loadSession"),
            Bool(prompt, "image"),
            Bool(prompt, "embeddedContext"),
            Bool(Get(capabilities, "mcpCapabilities"), "http"),
            Bool(Get(capabilities, "mcpCapabilities"), "sse"),
            // A capability object ({}) means "supported".
            Get(Get(capabilities, "sessionCapabilities"), "list").ValueKind == JsonValueKind.Object,
            Get(Get(capabilities, "sessionCapabilities"), "delete").ValueKind == JsonValueKind.Object);
    }

    private static AuthMethod AuthMethodOf(JsonElement e) => new(
        Str(e, "id") ?? "",
        Str(e, "name") ?? Str(e, "id") ?? "",
        Str(e, "description"),
        Str(e, "type") ?? "agent",
        Array(e, "args").Where(a => a.ValueKind == JsonValueKind.String).Select(a => a.GetString()!).ToList(),
        Get(e, "env") is { ValueKind: JsonValueKind.Object } env
            ? env.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String)
                .ToDictionary(p => p.Name, p => p.Value.GetString()!)
            : new Dictionary<string, string>());

    public static SessionState Session(JsonElement result, string? sessionId = null)
    {
        var modes = Get(result, "modes");
        return new SessionState(
            sessionId ?? Str(result, "sessionId") ?? "",
            Array(modes, "availableModes").Select(m => new SessionMode(Str(m, "id") ?? "", Str(m, "name") ?? Str(m, "id") ?? "", Str(m, "description"))).ToList(),
            Str(modes, "currentModeId"),
            ConfigOptions(Get(result, "configOptions")));
    }

    public static IReadOnlyList<ConfigOption> ConfigOptions(JsonElement options) =>
        options.ValueKind != JsonValueKind.Array
            ? []
            : options.EnumerateArray()
                .Where(o => Str(o, "type") is null or "select")
                .Select(o => new ConfigOption(
                    Str(o, "id") ?? "",
                    Str(o, "name") ?? Str(o, "id") ?? "",
                    Str(o, "description"),
                    Str(o, "category"),
                    Get(o, "currentValue") is { ValueKind: JsonValueKind.String } current ? current.GetString()! : "",
                    Array(o, "options").Select(c => new ConfigChoice(Str(c, "value") ?? "", Str(c, "name") ?? Str(c, "value") ?? "", Str(c, "description"))).ToList()))
                .ToList();

    public static StopReason StopReasonOf(JsonElement result) => Str(result, "stopReason") switch
    {
        "end_turn" => StopReason.EndTurn,
        "max_tokens" => StopReason.MaxTokens,
        "max_turn_requests" => StopReason.MaxTurnRequests,
        "refusal" => StopReason.Refusal,
        "cancelled" => StopReason.Cancelled,
        _ => StopReason.Other,
    };

    /// <summary>The update in "session/update" params, or null for a kind the IDE does not use.</summary>
    public static SessionUpdate? Update(JsonElement update)
    {
        switch (Str(update, "sessionUpdate"))
        {
            case "agent_message_chunk":
                return Chunk(MessageRole.Agent, update);
            case "agent_thought_chunk":
                return Chunk(MessageRole.Thought, update);
            case "user_message_chunk":
                return Chunk(MessageRole.User, update);
            case "tool_call":
                return ToolCall(update, isNew: true);
            case "tool_call_update":
                return ToolCall(update, isNew: false);
            case "plan":
                return new PlanUpdate(Array(update, "entries")
                    .Select(e => new PlanEntry(Str(e, "content") ?? "", Str(e, "status") ?? "pending", Str(e, "priority"))).ToList());
            case "current_mode_update":
                return Str(update, "currentModeId") is { } mode ? new ModeUpdate(mode) : null;
            case "config_option_update":
                return new ConfigOptionsUpdate(ConfigOptions(Get(update, "configOptions")));
            case "usage_update":
                return new UsageUpdate(Long(update, "used"), Long(update, "size"));
            case "session_info_update":
                return Str(update, "title") is { Length: > 0 } title ? new TitleUpdate(title) : null;
            case "available_commands_update":
                return new CommandsUpdate(Array(update, "availableCommands")
                    .Select(c => new AgentCommand(Str(c, "name") ?? "", Str(c, "description"), Str(Get(c, "input"), "hint"))).ToList());
            default:
                return null;
        }
    }

    private static MessageChunk? Chunk(MessageRole role, JsonElement update)
    {
        var content = Get(update, "content");
        return Str(content, "type") == "text" && Str(content, "text") is { } text
            ? new MessageChunk(role, text, Str(update, "messageId"))
            : null;
    }

    private static ToolCallUpdate? ToolCall(JsonElement update, bool isNew)
    {
        if (Str(update, "toolCallId") is not { } id)
        {
            return null;
        }

        var (output, diffs) = Content(update);
        var meta = Get(update, "_meta");

        // Codex streams a command's output in _meta ("terminal_output_delta") and its exit code in "terminal_exit".
        var delta = Str(Get(meta, "terminal_output_delta"), "data");
        int? exitCode = Get(Get(meta, "terminal_exit"), "exit_code") is { ValueKind: JsonValueKind.Number } code ? code.GetInt32() : null;

        return new ToolCallUpdate(id, isNew, Str(update, "title"), Str(update, "kind"), StatusOf(Str(update, "status")),
            CommandOf(Get(update, "rawInput")), output, delta, diffs, exitCode);
    }

    /// <summary>"content" replaces the tool call's content: its text blocks become the output, "diff" items the diffs.</summary>
    private static (string? Output, IReadOnlyList<FileDiff>? Diffs) Content(JsonElement update)
    {
        if (Get(update, "content") is not { ValueKind: JsonValueKind.Array } content)
        {
            return (null, null);
        }

        var text = new StringBuilder();
        var hasText = false;
        var diffs = new List<FileDiff>();
        foreach (var item in content.EnumerateArray())
        {
            switch (Str(item, "type"))
            {
                case "content" when Get(item, "content") is var block && Str(block, "type") == "text":
                    if (hasText)
                    {
                        text.Append('\n');
                    }

                    text.Append(Str(block, "text"));
                    hasText = true;
                    break;
                case "diff" when Str(item, "path") is { } path && Str(item, "newText") is { } newText:
                    diffs.Add(new FileDiff(path, Str(item, "oldText"), newText));
                    break;
            }
        }

        return (hasText ? text.ToString() : null, diffs);
    }

    private static ToolCallStatus? StatusOf(string? status) => status switch
    {
        "pending" => ToolCallStatus.Pending,
        "in_progress" => ToolCallStatus.InProgress,
        "completed" => ToolCallStatus.Completed,
        "failed" => ToolCallStatus.Failed,
        _ => null,
    };

    /// <summary>The command of a tool call that runs one ("command" as a string or as a list of words), or null.</summary>
    private static string? CommandOf(JsonElement rawInput) => Get(rawInput, "command") switch
    {
        { ValueKind: JsonValueKind.String } s => s.GetString(),
        { ValueKind: JsonValueKind.Array } words => string.Join(" ", words.EnumerateArray().Where(w => w.ValueKind == JsonValueKind.String).Select(w => w.GetString())),
        _ => null,
    };

    public static PermissionRequest Permission(JsonElement p)
    {
        var toolCall = Get(p, "toolCall");
        var (_, diffs) = Content(toolCall);
        return new PermissionRequest(
            Str(p, "sessionId") ?? "",
            Str(toolCall, "toolCallId") ?? "",
            Str(toolCall, "title"),
            Str(toolCall, "kind"),
            CommandOf(Get(toolCall, "rawInput")),
            diffs ?? [],
            Array(p, "options").Select(o => new PermissionOption(Str(o, "optionId") ?? "", Str(o, "name") ?? "", Str(o, "kind") ?? "")).ToList());
    }

    public static object PromptBlockJson(PromptBlock block) => block switch
    {
        PromptText text => new { type = "text", text = text.Text },
        PromptFile { Text: { } content } file => new
        {
            type = "resource",
            resource = new { uri = new Uri(file.Path).AbsoluteUri, text = content, mimeType = file.MimeType },
        },
        PromptFile file => new
        {
            type = "resource_link",
            uri = new Uri(file.Path).AbsoluteUri,
            name = System.IO.Path.GetFileName(file.Path),
        },
        PromptImage image => new { type = "image", mimeType = image.MimeType, data = Convert.ToBase64String(image.Data) },
        _ => throw new ArgumentException("unknown prompt block", nameof(block)),
    };

    // ---------- lenient access ----------

    internal static JsonElement Get(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var value) ? value : default;

    internal static string? Str(JsonElement e, string name) =>
        Get(e, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static bool Bool(JsonElement e, string name) => Get(e, name).ValueKind == JsonValueKind.True;

    private static long Long(JsonElement e, string name) =>
        Get(e, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var n) ? n : 0;

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        Get(e, name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];
}
