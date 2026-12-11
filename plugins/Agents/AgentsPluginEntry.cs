using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentsPlugin.Chat;
using AgentsPlugin.Review;
using AgentsPlugin.Mcp;
using AgentsPlugin.Setup;
using Atoll.Core.Security;
using Atoll.Core.Settings;
using Atoll.Languages.Lsp;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using Atoll.Core.Localization;

namespace AgentsPlugin;

/// <summary>
/// AI agents in a chat panel (right island by default) over the Agent Client Protocol: Codex on the user's
/// ChatGPT subscription, Claude on the user's Anthropic API key; Claude Code on a Claude subscription runs
/// in a terminal tab. Nothing runs until the panel is opened; agent processes stop when idle.
/// </summary>
public sealed class AgentsPluginEntry : IIdePlugin
{
    /// <summary>An agent nobody talks to for this long is stopped (it comes back on the next message).</summary>
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Claude in the chat works on an Anthropic API key only (paid per use; a claude.ai subscription may not be
    /// used by a third-party product). Off by the owner's decision of 06.12.2026: in the chat only Codex for
    /// now; Claude on a subscription is Claude Code in a terminal tab. The code stays tested for later.
    /// </summary>
    private static readonly bool ClaudeChatEnabled = false;

    private static string DataFolder => Path.Combine(SettingsStore.Folder, "extensions", "agents");

    /// <summary>The agent the user picked last ("codex", "claude").</summary>
    /// <summary>The IDE's own list of an agent's conversations (used when the agent does not list them).</summary>
    private static SessionIndex History(IAgentSetup agent) => new(Path.Combine(DataFolder, "history", agent.Id + ".json"));

    private static string ChoiceFile => Path.Combine(DataFolder, "agent.txt");

    private readonly List<IDisposable> _registrations = new();
    private IIdeHost? _host;
    private ISidePanel? _side;
    private List<ChatController>? _chats;
    private ChatPanel? _panel;
    private ClaudeCodeTerminal? _claude;

    public void Activate(IIdeHost host)
    {
        _host = host;
        _side = host.AddSidePanel(new SidePanelOptions
        {
            Id = "agents",
            Title = L.T("agents.panel.title", "Agents"),
            ToolTip = L.T("agents.panel.tip", "AI agents: Codex with a ChatGPT subscription, Claude Code in a terminal tab"),
            Icon = Icons.Agent,
            DefaultSide = SidePanelSide.Right,
            ShowTitle = false, // the chat has its own header with the agent
            CreateContent = () => EnsurePanel(),
            Shown = () => EnsurePanel().OnShown(),
        });
        _registrations.Add(_side);
        _registrations.Add(host.AddCommand("agents.newChat", L.T("agents.command.newChat", "Agents: New Chat"), null, () =>
        {
            _side?.Show();
            _ = EnsurePanel().Current.NewChatAsync();
        }));
        _registrations.Add(host.AddCommand("agents.stop", L.T("agents.command.stop", "Agents: Stop the Agent"), null, () => _panel?.Current.StopAgent()));
        _registrations.Add(host.AddCommand("agents.claudeCode", L.T("agents.command.claudeCode", "Agents: Claude Code in a Terminal"), null, OpenClaudeCode));
        _registrations.Add(host.AddCommand("agents.claudeCode.continue", L.T("agents.command.claudeCodeContinue", "Agents: Claude Code — Continue the Last Conversation"), null,
            () => OpenClaudeCode(ClaudeCodeStart.Continue)));
        _registrations.Add(host.AddCommand("agents.claudeCode.resume", L.T("agents.command.claudeCodeResume", "Agents: Claude Code — Choose a Conversation"), null,
            () => OpenClaudeCode(ClaudeCodeStart.Choose)));
        _registrations.Add(host.AddTerminalLauncher("Claude Code", L.T("agents.launcher.tip", "The official Claude Code with your Claude subscription in the project folder"), OpenClaudeCode));

        host.RootFolderChanged += OnRootFolderChanged;
        host.TrustChanged += OnTrustChanged;
        host.Editor.ActiveChanged += OnActiveChanged;
    }

    public void Deactivate()
    {
        if (_host is { } host)
        {
            host.RootFolderChanged -= OnRootFolderChanged;
            host.TrustChanged -= OnTrustChanged;
            host.Editor.ActiveChanged -= OnActiveChanged;
        }

        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _registrations.Clear();
        _panel?.Detach();
        foreach (var chat in _chats ?? [])
        {
            chat.Dispose();
        }

        _chats = null;
        _panel = null;
        _claude = null;
        _side = null;
        _host = null;
    }

    private List<ChatController> EnsureChats()
    {
        if (_chats is null)
        {
            var host = _host ?? throw new InvalidOperationException("The agents plugin is not active");

            // The same store and Node.js as the language servers (see LanguageHost).
            var installer = new ServerInstaller(Path.Combine(SettingsStore.Folder, "plugins"), Path.Combine(SettingsStore.Folder, "packages"),
                new NodeRuntime(Path.Combine(SettingsStore.Folder, "runtime", "node")));
            var review = new TurnReview(new SnapshotStore(Path.Combine(DataFolder, "snapshots")));
            var mcp = Mcp(host);
            var codex = new CodexSetup(installer);
            _chats = [new ChatController(host, codex, IdleTimeout, review, mcp, History(codex))];
            if (ClaudeChatEnabled)
            {
                ISecretStore secrets = OperatingSystem.IsWindows() ? new WindowsSecretStore() : new MemorySecretStore();
                var claude = new ClaudeSetup(installer, secrets, Path.Combine(DataFolder, "claude-config"),
                    installClaudeCode: () => _ = ClaudeCode().OfferInstallAsync(forChat: true));
                _chats.Add(new ChatController(host, claude, IdleTimeout, review, mcp, History(claude)));
            }
        }

        return _chats;
    }

    private ChatPanel EnsurePanel()
    {
        if (_panel is null)
        {
            var chats = EnsureChats();
            var chosen = ReadChoice();
            var current = chats.FirstOrDefault(c => c.Agent.Id == chosen) ?? chats[0];
            _panel = new ChatPanel(chats, current, _host!, SaveChoice, OpenClaudeCode);
        }

        return _panel;
    }

    private static string? ReadChoice()
    {
        try
        {
            return File.Exists(ChoiceFile) ? File.ReadAllText(ChoiceFile).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void SaveChoice(ChatController chat)
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(ChoiceFile, chat.Agent.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Next time the panel opens with Codex: not worth bothering the user.
        }
    }

    private McpSource? _mcp;

    /// <summary>MCP servers: the user's list next to the IDE's settings, approvals of project servers in the plugin's data.</summary>
    private McpSource Mcp(IIdeHost host) => _mcp ??= new McpSource(Path.Combine(SettingsStore.Folder, "mcp.json"),
        new McpApprovals(Path.Combine(DataFolder, "mcp-approved.json")), host.IsTrusted);

    private ClaudeCodeTerminal ClaudeCode()
    {
        var host = _host ?? throw new InvalidOperationException("The agents plugin is not active");
        return _claude ??= new ClaudeCodeTerminal(host,
            mcpConfig: folder => Mcp(host).WriteForClaudeCode(Path.Combine(DataFolder, "claude-code-mcp.json"), folder));
    }

    private void OpenClaudeCode() => OpenClaudeCode(ClaudeCodeStart.New);

    private void OpenClaudeCode(ClaudeCodeStart start)
    {
        if (_host is not null)
        {
            _ = ClaudeCode().OpenAsync(start);
        }
    }

    private void OnRootFolderChanged()
    {
        if (_chats is { } chats && _side?.IsVisible == true)
        {
            foreach (var chat in chats)
            {
                _ = chat.FolderChangedAsync();
            }
        }
    }

    private void OnActiveChanged() => _panel?.UpdateAttachments();

    private void OnTrustChanged()
    {
        foreach (var chat in _chats ?? [])
        {
            _ = chat.TrustChangedAsync();
        }
    }
}
