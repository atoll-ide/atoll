using System;
using System.Collections.Generic;
using System.Text;

namespace AgentsPlugin.Acp;

/// <summary>One entry of the conversation as the chat shows it.</summary>
public abstract class TranscriptItem
{
}

/// <summary>A message: the user's, the agent's answer, or its reasoning. Chunks of one message are joined.</summary>
public sealed class TextItem : TranscriptItem
{
    private readonly StringBuilder _text = new();

    internal TextItem(MessageRole role, string? messageId)
    {
        Role = role;
        MessageId = messageId;
    }

    public MessageRole Role { get; }

    public string? MessageId { get; }

    public string Text => _text.ToString();

    /// <summary>What went along with the user's message ("README.md", "выделение"), for the chat to show.</summary>
    public IReadOnlyList<string> Attachments { get; internal set; } = [];

    internal void Append(string text) => _text.Append(text);
}

/// <summary>A command the agent ran, a file it read or edited...: its state and what it printed.</summary>
public sealed class ToolCallItem : TranscriptItem
{
    /// <summary>The output kept per tool call; longer output keeps its end (where errors and results are).</summary>
    public const int MaxOutputLength = 64 * 1024;

    private readonly StringBuilder _output = new();

    internal ToolCallItem(string id) => Id = id;

    public string Id { get; }

    public string Title { get; private set; } = "";

    /// <summary>ACP's tool kind: "read", "edit", "delete", "move", "search", "execute", "think", "fetch", "other".</summary>
    public string Kind { get; private set; } = "other";

    public ToolCallStatus Status { get; private set; } = ToolCallStatus.Pending;

    public string? Command { get; private set; }

    public int? ExitCode { get; private set; }

    public IReadOnlyList<FileDiff> Diffs { get; private set; } = [];

    /// <summary>The start of the output was dropped to keep it under <see cref="MaxOutputLength"/>.</summary>
    public bool OutputTruncated { get; private set; }

    public string Output => _output.ToString();

    internal void Apply(ToolCallUpdate update)
    {
        Title = update.Title ?? Title;
        Kind = update.Kind ?? Kind;
        Status = update.Status ?? Status;
        Command = update.Command ?? Command;
        ExitCode = update.ExitCode ?? ExitCode;
        if (update.Diffs is { Count: > 0 } diffs)
        {
            Diffs = diffs;
        }

        if (update.Output is { } output)
        {
            _output.Clear();
            OutputTruncated = false;
            AppendOutput(output);
        }

        if (update.OutputDelta is { } delta)
        {
            AppendOutput(delta);
        }
    }

    private void AppendOutput(string text)
    {
        _output.Append(text);
        if (_output.Length > MaxOutputLength)
        {
            _output.Remove(0, _output.Length - MaxOutputLength);
            OutputTruncated = true;
        }
    }
}

/// <summary>
/// The conversation of one session, built from the updates the agent sends: messages, tool calls, the plan
/// and the session's state (mode, settings, title, context use). Not thread-safe: apply updates on one
/// thread (the UI thread), the events come on it.
/// </summary>
public sealed class Transcript
{
    private readonly List<TranscriptItem> _items = new();
    private readonly Dictionary<string, ToolCallItem> _toolCalls = new(StringComparer.Ordinal);

    public Transcript(SessionState session)
    {
        SessionId = session.SessionId;
        Modes = session.Modes;
        CurrentModeId = session.CurrentModeId;
        ConfigOptions = session.ConfigOptions;
    }

    public string SessionId { get; }

    public IReadOnlyList<TranscriptItem> Items => _items;

    public IReadOnlyList<SessionMode> Modes { get; private set; }

    public string? CurrentModeId { get; private set; }

    public IReadOnlyList<ConfigOption> ConfigOptions { get; private set; }

    public IReadOnlyList<PlanEntry> Plan { get; private set; } = [];

    public IReadOnlyList<AgentCommand> Commands { get; private set; } = [];

    public string? Title { get; private set; }

    public UsageUpdate? Usage { get; private set; }

    /// <summary>
    /// The modes and settings of a conversation opened from the history: known only when session/load answers,
    /// after the agent replayed the conversation into this transcript.
    /// </summary>
    public void SetSession(SessionState session)
    {
        Modes = session.Modes;
        CurrentModeId = session.CurrentModeId ?? CurrentModeId;
        if (session.ConfigOptions.Count > 0)
        {
            ConfigOptions = session.ConfigOptions;
        }

        StateChanged?.Invoke();
    }

    /// <summary>An entry was added at the end.</summary>
    public event Action<TranscriptItem>? ItemAdded;

    /// <summary>An entry changed (more text, new output, another status).</summary>
    public event Action<TranscriptItem>? ItemChanged;

    /// <summary>Mode, settings, plan, commands, title or usage changed.</summary>
    public event Action? StateChanged;

    /// <summary>What the user sent (the agent does not echo it back during a turn) and what went along with it.</summary>
    public void AddUserMessage(string text, IReadOnlyList<string>? attachments = null)
    {
        var item = new TextItem(MessageRole.User, null) { Attachments = attachments ?? [] };
        item.Append(text);
        Add(item);
    }

    /// <summary>An entry the IDE adds itself (the files a turn changed).</summary>
    public void AddItem(TranscriptItem item) => Add(item);

    /// <summary>Tells the chat that an entry the IDE added changed.</summary>
    public void NotifyChanged(TranscriptItem item) => ItemChanged?.Invoke(item);

    public void Apply(SessionUpdate update)
    {
        switch (update)
        {
            case MessageChunk chunk:
                AppendChunk(chunk);
                break;
            case ToolCallUpdate call:
                ApplyToolCall(call);
                break;
            case PlanUpdate plan:
                Plan = plan.Entries;
                StateChanged?.Invoke();
                break;
            case ModeUpdate mode:
                CurrentModeId = mode.ModeId;
                StateChanged?.Invoke();
                break;
            case ConfigOptionsUpdate options:
                SetConfigOptions(options.Options);
                break;
            case UsageUpdate usage:
                Usage = usage;
                StateChanged?.Invoke();
                break;
            case TitleUpdate title:
                Title = title.Title;
                StateChanged?.Invoke();
                break;
            case CommandsUpdate commands:
                Commands = commands.Commands;
                StateChanged?.Invoke();
                break;
        }
    }

    /// <summary>The settings after a change the user made (the agent's answer to it).</summary>
    public void SetConfigOptions(IReadOnlyList<ConfigOption> options)
    {
        ConfigOptions = options;
        StateChanged?.Invoke();
    }

    /// <summary>A chunk continues the last message if it is of the same role (and the same message, when ids are given).</summary>
    private void AppendChunk(MessageChunk chunk)
    {
        if (_items.Count > 0 && _items[^1] is TextItem last && last.Role == chunk.Role
            && (chunk.MessageId is null || last.MessageId is null || chunk.MessageId == last.MessageId))
        {
            last.Append(chunk.Text);
            ItemChanged?.Invoke(last);
            return;
        }

        var item = new TextItem(chunk.Role, chunk.MessageId);
        item.Append(chunk.Text);
        Add(item);
    }

    private void ApplyToolCall(ToolCallUpdate update)
    {
        if (_toolCalls.TryGetValue(update.ToolCallId, out var known))
        {
            known.Apply(update);
            ItemChanged?.Invoke(known);
            return;
        }

        // An update for a call never announced (or announced before the IDE listened) starts it.
        var item = new ToolCallItem(update.ToolCallId);
        item.Apply(update);
        _toolCalls[item.Id] = item;
        Add(item);
    }

    private void Add(TranscriptItem item)
    {
        _items.Add(item);
        ItemAdded?.Invoke(item);
    }
}
