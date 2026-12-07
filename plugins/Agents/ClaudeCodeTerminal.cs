using System;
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
    private ITerminalTab? _tab;
    private ITerminalTab? _install;

    public ClaudeCodeTerminal(IIdeHost host, Func<string?>? find = null)
    {
        _host = host;
        _find = find ?? ClaudeCodeLocator.Find;
    }

    /// <summary>Shows the running Claude Code, or starts it (asking for trust or installation first when needed).</summary>
    public async Task OpenAsync()
    {
        if (_tab is { HasExited: false } running)
        {
            running.Activate();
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

        _tab = _host.OpenTerminal(new TerminalRequest { Title = "Claude Code", Program = program, WorkingDirectory = folder });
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
