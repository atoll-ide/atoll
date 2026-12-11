using System.Collections.Generic;

namespace AgentsPlugin.Acp;

// What the Agent Client Protocol (agentclientprotocol.com, protocol version 1) carries, as far as the
// IDE uses it. Fields the IDE does not show are not modelled; unknown updates are skipped.

public sealed record AgentInfo(string Name, string Title, string Version);

/// <summary>
/// A way to sign in the agent offers. <see cref="Type"/> "agent": the client calls "authenticate" and the
/// agent does the rest (opens a browser...); "terminal": the client runs the agent program again with
/// <see cref="Args"/> and <see cref="Env"/> in a terminal, and waits for it to exit.
/// </summary>
public sealed record AuthMethod(string Id, string Name, string? Description, string Type,
    IReadOnlyList<string> Args, IReadOnlyDictionary<string, string> Env);

/// <summary>
/// What the agent said about itself. <see cref="McpHttp"/> / <see cref="McpSse"/>: MCP servers over HTTP / SSE may
/// be passed (stdio always may); <see cref="CanListSessions"/> / <see cref="CanDeleteSessions"/>: session/list and
/// session/delete (sessionCapabilities).
/// </summary>
public sealed record InitializeResult(int ProtocolVersion, AgentInfo Agent, IReadOnlyList<AuthMethod> AuthMethods,
    bool CanLoadSession, bool AcceptsImages, bool AcceptsEmbeddedContext,
    bool McpHttp = false, bool McpSse = false, bool CanListSessions = false, bool CanDeleteSessions = false);

/// <summary>A past conversation for the history: its id, title (when the agent or the IDE knows one) and last activity.</summary>
public sealed record SessionSummary(string SessionId, string? Title, System.DateTimeOffset? UpdatedAt);

/// <summary>A session mode, e.g. Codex's "read-only" (asks before every change) or "agent" (asks only about risky ones).</summary>
public sealed record SessionMode(string Id, string Name, string? Description);

public sealed record ConfigChoice(string Value, string Name, string? Description);

/// <summary>A session setting with a list of values: model, reasoning effort, mode...</summary>
public sealed record ConfigOption(string Id, string Name, string? Description, string? Category, string CurrentValue,
    IReadOnlyList<ConfigChoice> Choices);

public sealed record SessionState(string SessionId, IReadOnlyList<SessionMode> Modes, string? CurrentModeId,
    IReadOnlyList<ConfigOption> ConfigOptions);

public enum MessageRole
{
    User,
    Agent,

    /// <summary>The agent's reasoning shown while it works.</summary>
    Thought,
}

public enum ToolCallStatus
{
    Pending,
    InProgress,
    Completed,
    Failed,
}

public enum StopReason
{
    EndTurn,
    MaxTokens,
    MaxTurnRequests,
    Refusal,
    Cancelled,
    Other,
}

/// <summary>A change the agent proposes or made: the whole old and new text of one file (old is null for a new file).</summary>
public sealed record FileDiff(string Path, string? OldText, string NewText);

/// <summary>A "session/update" notification, parsed.</summary>
public abstract record SessionUpdate;

public sealed record MessageChunk(MessageRole Role, string Text, string? MessageId) : SessionUpdate;

/// <summary>
/// A tool call started ("tool_call", <see cref="IsNew"/>) or changed ("tool_call_update"): null fields did
/// not change. <see cref="Output"/> replaces the output shown so far, <see cref="OutputDelta"/> is added to it.
/// </summary>
public sealed record ToolCallUpdate(string ToolCallId, bool IsNew, string? Title, string? Kind, ToolCallStatus? Status,
    string? Command, string? Output, string? OutputDelta, IReadOnlyList<FileDiff>? Diffs, int? ExitCode) : SessionUpdate;

public sealed record PlanEntry(string Content, string Status, string? Priority);

/// <summary>The whole plan: every update replaces the previous one.</summary>
public sealed record PlanUpdate(IReadOnlyList<PlanEntry> Entries) : SessionUpdate;

public sealed record ModeUpdate(string ModeId) : SessionUpdate;

public sealed record ConfigOptionsUpdate(IReadOnlyList<ConfigOption> Options) : SessionUpdate;

/// <summary>How much of the context window is used (tokens).</summary>
public sealed record UsageUpdate(long Used, long Size) : SessionUpdate;

public sealed record TitleUpdate(string Title) : SessionUpdate;

public sealed record AgentCommand(string Name, string? Description, string? InputHint);

/// <summary>The agent's own slash commands ("/plan", "/status"...).</summary>
public sealed record CommandsUpdate(IReadOnlyList<AgentCommand> Commands) : SessionUpdate;

/// <summary>A choice the user can make: kind is "allow_once", "allow_always", "reject_once" or "reject_always".</summary>
public sealed record PermissionOption(string OptionId, string Name, string Kind);

/// <summary>The agent asks before running a command or changing files.</summary>
public sealed record PermissionRequest(string SessionId, string ToolCallId, string? Title, string? Kind, string? Command,
    IReadOnlyList<FileDiff> Diffs, IReadOnlyList<PermissionOption> Options);

/// <summary>A part of a prompt: text, or a file (its text sent along when given, otherwise only a link to it).</summary>
public abstract record PromptBlock;

public sealed record PromptText(string Text) : PromptBlock;

public sealed record PromptFile(string Path, string? Text, string? MimeType = null) : PromptBlock;

/// <summary>A picture (only when the agent takes images, see <see cref="InitializeResult.AcceptsImages"/>).</summary>
public sealed record PromptImage(string MimeType, byte[] Data) : PromptBlock;
