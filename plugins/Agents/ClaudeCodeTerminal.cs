using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using AgentsPlugin.Setup;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace AgentsPlugin;

/// <summary>
/// Claude Code on the user's own subscription: the official program, unchanged, in a terminal tab of the
/// open folder. It signs in itself (in the browser, on first start); the IDE does not touch its sign-in or
/// tokens. Anthropic does not allow third-party products to use a claude.ai subscription otherwise
/// (CLAUDE.md, "ИИ-чат"). Not installed: Anthropic's own installer runs in a visible tab, after the user agrees.
/// </summary>
internal sealed class ClaudeCodeTerminal
{
    private readonly IIdeHost _host;
    private readonly Func<string?> _find;
    private readonly Func<string, string?>? _mcpConfig;
    private ITerminalTab? _tab;
    private ITerminalTab? _install;

    /// <param name="mcpConfig">
    /// Writes the user's MCP servers for Claude Code (its --mcp-config file) for the folder and returns the file;
    /// null when there are none. The project's own .mcp.json Claude Code reads and approves by itself.
    /// </param>
    public ClaudeCodeTerminal(IIdeHost host, Func<string?>? find = null, Func<string, string?>? mcpConfig = null)
    {
        _host = host;
        _find = find ?? ClaudeCodeLocator.Find;
        _mcpConfig = mcpConfig;
    }

    /// <summary>
    /// The arguments for the official program: its own flags only (code.claude.com/docs/en/cli-reference) —
    /// --continue / --resume for a past conversation, --mcp-config for the user's MCP servers.
    /// </summary>
    internal static IReadOnlyList<string> Arguments(ClaudeCodeStart start, string? mcpConfigFile)
    {
        var args = new List<string>();
        if (start == ClaudeCodeStart.Continue)
        {
            args.Add("--continue");
        }
        else if (start == ClaudeCodeStart.Choose)
        {
            args.Add("--resume");
        }

        if (mcpConfigFile is not null)
        {
            args.Add("--mcp-config");
            args.Add(mcpConfigFile);
        }

        return args;
    }

    /// <summary>
    /// Shows the running Claude Code, or starts it (asking for trust or installation first when needed): a new
    /// conversation, the last one of the folder, or one chosen from Claude Code's own list.
    /// </summary>
    public async Task OpenAsync(ClaudeCodeStart start = ClaudeCodeStart.New)
    {
        if (_tab is { HasExited: false } running)
        {
            running.Activate();
            if (start != ClaudeCodeStart.New)
            {
                // One Claude Code per folder: inside it, /resume switches to another conversation.
                _host.SetStatus(L.T("agents.claudeCode.running", "Claude Code is already open — type /resume in it to switch to another conversation"));
            }

            return;
        }

        if (_host.RootFolder is not { } folder)
        {
            _host.SetStatus(L.T("agents.claudeCode.openFolder", "Claude Code: open a project folder — it works in it"));
            return;
        }

        if (!_host.IsTrusted(folder))
        {
            var trust = await _host.ShowBannerAsync("agents-claude-trust",
                L.T("agents.claudeCode.untrusted", "Claude Code reads files and runs commands in the project folder. This folder is not marked as trusted."),
                [L.T("agents.claudeCode.trustAndRun", "Trust the Folder and Run"), L.T("agents.claudeCode.cancel", "Cancel")]);
            if (trust != 0)
            {
                return;
            }

            _host.TrustRootFolder();
            if (!_host.IsTrusted(folder))
            {
                return;
            }
        }

        if (_find() is not { } program)
        {
            await OfferInstallAsync();
            return;
        }

        string? mcp = null;
        try
        {
            mcp = _mcpConfig?.Invoke(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _host.SetStatus(L.T("agents.claudeCode.mcpFailed", "Claude Code starts without your MCP servers: {0}", ex.Message));
        }

        _tab = _host.OpenTerminal(new TerminalRequest
        {
            Title = "Claude Code",
            Program = program,
            Arguments = [.. Arguments(start, mcp)],
            WorkingDirectory = folder,
        });
        if (mcp is not null)
        {
            // The file holds the filled-in values and is read only at the start: gone with the tab.
            var tab = _tab;
            tab.Exited += _ => Mcp.McpSource.DeleteQuietly(mcp);
        }
    }

    /// <summary>
    /// Offers Anthropic's installer (a question above the editor, then a visible tab). <paramref name="forChat"/>:
    /// for the chat on an API key, where no subscription is needed; otherwise the tab opens Claude Code when done.
    /// </summary>
    public async Task OfferInstallAsync(bool forChat = false)
    {
        if (_install is { HasExited: false } installing)
        {
            installing.Activate();
            return;
        }

        var answer = await _host.ShowBannerAsync("agents-claude-install",
            L.T("agents.claudeCode.notInstalled", "Claude Code is not installed. Install it with Anthropic's official installer? It opens in a terminal tab")
            + $"(PowerShell: {ClaudeCodeLocator.InstallCommand}). "
            + (forChat
                ? L.T("agents.claudeCode.noSubscription", "A Claude subscription is not needed for the chat with an API key.")
                : L.T("agents.claudeCode.subscription", "A Claude Pro, Max, Team or Enterprise subscription or a Console account is needed.")),
            [L.T("agents.claudeCode.install", "Install"), L.T("agents.claudeCode.instructions", "Anthropic's Instructions"), L.T("agents.claudeCode.notNow", "Not Now")]);
        switch (answer)
        {
            case 0:
                _install = _host.OpenTerminal(new TerminalRequest
                {
                    Title = L.T("agents.claudeCode.installTitle", "Installing Claude Code"),
                    Program = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                    Arguments = ["-NoProfile", "-Command", ClaudeCodeLocator.InstallCommand],
                });
                _install.Exited += code =>
                {
                    if (code == 0)
                    {
                        if (forChat)
                        {
                            _host.SetStatus(L.T("agents.claudeCode.installedRetry", "Claude Code is installed — click “Retry” on the Agents panel"));
                        }
                        else
                        {
                            _host.SetStatus(L.T("agents.claudeCode.installed", "Claude Code is installed"));
                            _ = OpenAsync();
                        }
                    }
                };
                break;
            case 1:
                try
                {
                    Process.Start(new ProcessStartInfo(ClaudeCodeLocator.SetupUrl) { UseShellExecute = true });
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    _host.SetStatus(L.T("agents.claudeCode.browserFailed", "Could not open the browser:") + ClaudeCodeLocator.SetupUrl);
                }

                break;
        }
    }
}

/// <summary>How Claude Code starts in its tab.</summary>
internal enum ClaudeCodeStart
{
    /// <summary>A new conversation.</summary>
    New,

    /// <summary>The last conversation of the folder (claude --continue).</summary>
    Continue,

    /// <summary>Claude Code's own list of the folder's conversations (claude --resume).</summary>
    Choose,
}
