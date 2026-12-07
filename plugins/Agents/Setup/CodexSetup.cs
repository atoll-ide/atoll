using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Languages;
using Atoll.Languages.Lsp;

namespace AgentsPlugin.Setup;

/// <summary>What is missing before Codex can run, and the copy of Codex that will be used.</summary>
public sealed record CodexSetupState(bool NeedsNode, bool NeedsAdapter, CodexCopy? Codex)
{
    /// <summary>No Codex on the machine: the IDE downloads its own (big).</summary>
    public bool NeedsCodex => Codex is null;

    public bool IsReady => !NeedsNode && !NeedsAdapter && !NeedsCodex;
}

/// <summary>
/// Gets Codex ready to run as an ACP agent: the adapter <c>@agentclientprotocol/codex-acp</c> (Apache-2.0)
/// from npm, run with the IDE's own Node.js and installed through the same store as the language servers;
/// the Codex program itself is the user's copy when there is one (see <see cref="CodexLocator"/>), else
/// <c>@openai/codex</c> (Apache-2.0) from npm. Installing is started only by the user.
/// </summary>
public sealed class CodexSetup : IAgentSetup
{
    public string Id => "codex";

    public string Name => "Codex";

    public string Description => "по подписке ChatGPT";

    public bool HasPlanLimits => true;

    public bool SignsInWithAgent => true;

    /// <summary>Checked together on 27.11.2026: the adapter asks for Codex ^0.172.0 and also runs the 0.171 of VS Code's extension.</summary>
    public const string AdapterPackage = "@agentclientprotocol/codex-acp";
    public const string AdapterVersion = "2.12.1";
    public const string CodexPackage = "@openai/codex";
    public const string CodexVersion = "0.172.0";

    /// <summary>About how much the adapter takes on disk (measured: 24 packages, 17 MB).</summary>
    public const long AdapterSize = 17L << 20;

    /// <summary>About how much Codex takes on disk (npm's unpacked size of the Windows x64 package: 549 MB).</summary>
    public const long CodexSize = 549L << 20;

    private const string PluginId = "agents";

    private readonly ServerInstaller _installer;
    private readonly Func<IReadOnlyList<CodexCopy>> _locate;

    public CodexSetup(ServerInstaller installer, Func<IReadOnlyList<CodexCopy>>? locate = null)
    {
        _installer = installer;
        _locate = locate ?? CodexLocator.FindAll;
    }

    /// <summary>The adapter only: the Codex it bundles is an optional dependency, left out.</summary>
    public static ServerDefinition Adapter { get; } = new()
    {
        Id = "codex-acp",
        Name = "Codex ACP",
        Languages = { "acp" },
        PluginId = PluginId,
        Npm = new NpmServer
        {
            Packages = { $"{AdapterPackage}@{AdapterVersion}" },
            BinPackage = AdapterPackage,
            OmitOptional = true,
        },
    };

    /// <summary>Codex from npm, for a machine without a copy: its program comes as an optional dependency for this platform.</summary>
    public static ServerDefinition Codex { get; } = new()
    {
        Id = "codex",
        Name = "Codex",
        Languages = { "acp" },
        PluginId = PluginId,
        Npm = new NpmServer
        {
            Packages = { $"{CodexPackage}@{CodexVersion}" },
            BinPackage = CodexPackage,
        },
    };

    /// <summary>What will be downloaded (sizes, licenses), and the user's Codex when there is one.</summary>
    public AgentSetupInfo Inspect()
    {
        var state = Check();
        if (state.IsReady)
        {
            return AgentSetupInfo.Ready;
        }

        var parts = new List<string>();
        if (state.NeedsNode)
        {
            parts.Add("Node.js для IDE — около 30 МБ, nodejs.org");
        }

        if (state.NeedsAdapter)
        {
            parts.Add($"адаптер Codex — около {AdapterSize >> 20} МБ, npm, Apache-2.0");
        }

        if (state.NeedsCodex)
        {
            parts.Add($"сам Codex — около {CodexSize >> 20} МБ, npm, Apache-2.0 (своего не нашлось)");
        }

        var found = state.Codex is { } codex ? $"\n\nCodex уже есть: {codex.Source}{(codex.Version is { } v ? " " + v : "")} — он и будет работать." : "";
        return new AgentSetupInfo(false, "Установить Codex",
            "Скачается:\n• " + string.Join("\n• ", parts) + found + "\n\nВсё ставится в папку IDE, система не меняется.", "Установить");
    }

    public Task<string?> InstallAsync(IProgress<string>? progress, CancellationToken cancellationToken) =>
        InstallAsync(Check(), progress, cancellationToken);

    public CodexSetupState Check() =>
        new(!_installer.Node.IsInstalled, !_installer.IsInstalled(Adapter), FindCodex());

    /// <summary>The user's own copy first; the one the IDE downloaded when there is none.</summary>
    private CodexCopy? FindCodex()
    {
        if (_locate().FirstOrDefault() is { } own)
        {
            return own;
        }

        return _installer.IsInstalled(Codex) && FindProgramIn(_installer.FolderOf(Codex)) is { } downloaded
            ? new CodexCopy(downloaded, "Atoll", Version.TryParse(CodexVersion, out var v) ? v : null)
            : null;
    }

    /// <summary>codex.exe inside the downloaded packages (node_modules\@openai\codex-win32-*\…).</summary>
    public static string? FindProgramIn(string folder)
    {
        var openai = Path.Combine(folder, "node_modules", "@openai");
        try
        {
            return Directory.Exists(openai)
                ? Directory.EnumerateFiles(openai, "codex.exe", SearchOption.AllDirectories).FirstOrDefault()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Downloads what <paramref name="state"/> says is missing: the IDE's Node.js, the adapter, Codex.
    /// Returns null on success, or what went wrong. <paramref name="progress"/> gets lines for the status bar.
    /// </summary>
    public async Task<string?> InstallAsync(CodexSetupState state, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (state.NeedsNode && await NodeSetup.EnsureAsync(_installer, progress, cancellationToken) is { } nodeError)
        {
            return nodeError;
        }

        if (state.NeedsAdapter)
        {
            progress?.Report($"Устанавливаю адаптер Codex ({AdapterPackage} {AdapterVersion})…");
            if (await _installer.InstallAsync(Adapter, cancellationToken) is { } adapterError)
            {
                return "адаптер Codex не установлен: " + adapterError;
            }
        }

        if (state.NeedsCodex)
        {
            progress?.Report($"Скачиваю Codex {CodexVersion} (около {CodexSize >> 20} МБ)…");
            if (await _installer.InstallAsync(Codex, cancellationToken) is { } codexError)
            {
                return "Codex не установлен: " + codexError;
            }

            if (FindProgramIn(_installer.FolderOf(Codex)) is null)
            {
                return "Codex установлен, но codex.exe в пакете не найден";
            }
        }

        return null;
    }

    /// <summary>How to start the adapter (node, its script, CODEX_PATH), or why it cannot start yet.</summary>
    public (AgentLaunch? Launch, string? Problem) Launch()
    {
        var state = Check();
        if (state.Codex is not { } codex)
        {
            return (null, "Codex не найден");
        }

        var (launch, problem) = _installer.FindLaunch(Adapter);
        if (launch is null)
        {
            return (null, problem ?? "адаптер Codex не установлен");
        }

        return (new AgentLaunch(launch.FileName, launch.Arguments, new Dictionary<string, string> { ["CODEX_PATH"] = codex.Path }), null);
    }
}

/// <summary>A program to start as an ACP agent.</summary>
public sealed record AgentLaunch(string FileName, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> Environment);
