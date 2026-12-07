using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using AgentsPlugin.Setup;
using Atoll.Sdk;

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
            _host.SetStatus("Claude Code: откройте папку проекта — он работает в ней");
            return;
        }

        if (!_host.IsTrusted(folder))
        {
            var trust = await _host.ShowBannerAsync("agents-claude-trust",
                "Claude Code читает файлы и запускает команды в папке проекта. Эта папка не отмечена как доверенная.",
                ["Доверять папке и запустить", "Отмена"]);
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
            "Claude Code не установлен. Установить официальным установщиком Anthropic? Он откроется во вкладке терминала "
            + $"(PowerShell: {ClaudeCodeLocator.InstallCommand}). "
            + (forChat
                ? "Для чата по ключу API подписка Claude не нужна."
                : "Нужна подписка Claude Pro, Max, Team или Enterprise либо аккаунт Console."),
            ["Установить", "Инструкция Anthropic", "Не сейчас"]);
        switch (answer)
        {
            case 0:
                _install = _host.OpenTerminal(new TerminalRequest
                {
                    Title = "Установка Claude Code",
                    Program = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                    Arguments = ["-NoProfile", "-Command", ClaudeCodeLocator.InstallCommand],
                });
                _install.Exited += code =>
                {
                    if (code == 0)
                    {
                        if (forChat)
                        {
                            _host.SetStatus("Claude Code установлен — нажмите «Повторить» на панели «Агенты»");
                        }
                        else
                        {
                            _host.SetStatus("Claude Code установлен");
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
                    _host.SetStatus("Не удалось открыть браузер: " + ClaudeCodeLocator.SetupUrl);
                }

                break;
        }
    }
}
