using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Languages;
using Atoll.Core.Security;
using Atoll.Languages.Lsp;
using Atoll.Core.Localization;

namespace AgentsPlugin.Setup;

/// <summary>
/// Claude in the chat, on the user's Anthropic API key only. The adapter <c>@agentclientprotocol/claude-agent-acp</c>
/// (Apache-2.0) runs Anthropic's Claude Agent SDK (its own license: use under Anthropic's legal terms, so it
/// is downloaded from npm on the user's machine, never shipped with the IDE). The SDK drives the Claude Code
/// program the user already installed (<see cref="ClaudeCodeLocator"/>); the copy npm would add as an
/// optional dependency (~416 MB) is left out.
/// <para>
/// The subscription stays out of it (Anthropic does not allow third-party products to use claude.ai sign-in,
/// CLAUDE.md "ИИ-чат"): the key goes in <c>ANTHROPIC_API_KEY</c>, which wins over any sign-in, and Claude runs
/// with its own settings folder (<c>CLAUDE_CONFIG_DIR</c> in the IDE's data), so it never sees the user's
/// <c>~/.claude</c> sign-in. The chat never offers the agent's own sign-in for Claude.
/// </para>
/// </summary>
public sealed class ClaudeSetup : IAgentSetup, IApiKeyAgent
{
    /// <summary>Checked 06.12.2026: 0.115.0 of 04.12, with the Agent SDK 0.3.333 (made for Claude Code 2.1.333).</summary>
    public const string AdapterPackage = "@agentclientprotocol/claude-agent-acp";
    public const string AdapterVersion = "0.115.0";

    /// <summary>The adapter and the SDK without the Claude Code copy (npm's unpacked sizes: 3.5 + 5.3 MB).</summary>
    public const long AdapterSize = 9L << 20;

    /// <summary>The oldest Claude Code the adapter runs (its README: "must be Claude Code 2.1.328 or newer").</summary>
    public static readonly Version MinClaudeCode = new(2, 1, 328);

    /// <summary>Where the key is kept in "Учётные данные Windows".</summary>
    public const string ApiKeySecret = "Atoll/agents/anthropic-api-key";

    private const string PluginId = "agents";

    private readonly ServerInstaller _installer;
    private readonly ISecretStore _secrets;
    private readonly string _configFolder;
    private readonly Func<string?> _findClaudeCode;
    private readonly Func<string, Version?> _readVersion;
    private readonly Action? _installClaudeCode;
    private readonly Dictionary<(string, DateTime), Version?> _versions = new();

    /// <param name="configFolder">Claude's own settings folder for the chat (not the user's ~/.claude).</param>
    /// <param name="installClaudeCode">Offers Anthropic's installer (in a terminal tab) when Claude Code is missing.</param>
    public ClaudeSetup(ServerInstaller installer, ISecretStore secrets, string configFolder,
        Func<string?>? findClaudeCode = null, Func<string, Version?>? readVersion = null, Action? installClaudeCode = null)
    {
        _installer = installer;
        _secrets = secrets;
        _configFolder = configFolder;
        _findClaudeCode = findClaudeCode ?? ClaudeCodeLocator.Find;
        _readVersion = readVersion ?? ReadVersion;
        _installClaudeCode = installClaudeCode;
    }

    public string Id => "claude";

    public string Name => "Claude";

    public string Description => L.T("agents.claude.description", "with an Anthropic API key");

    public bool HasPlanLimits => false;

    public bool SignsInWithAgent => false;

    /// <summary>The adapter only: the Claude Code copy the SDK brings as an optional dependency is left out.</summary>
    public static ServerDefinition Adapter { get; } = new()
    {
        Id = "claude-agent-acp",
        Name = "Claude ACP",
        Languages = { "acp" },
        PluginId = PluginId,
        Npm = new NpmServer
        {
            Packages = { $"{AdapterPackage}@{AdapterVersion}" },
            BinPackage = AdapterPackage,
            OmitOptional = true,
            LockPath = NpmLocks.PathOf("claude-agent-acp"),
        },
    };

    public bool HasApiKey => !string.IsNullOrWhiteSpace(_secrets.Get(ApiKeySecret));

    public void SetApiKey(string key) => _secrets.Set(ApiKeySecret, key.Trim());

    public void DeleteApiKey() => _secrets.Delete(ApiKeySecret);

    public AgentSetupInfo Inspect()
    {
        if (_findClaudeCode() is not { } claude)
        {
            return new AgentSetupInfo(false, L.T("agents.claude.needsCode.title", "Claude Code Is Needed"),
                L.T("agents.claude.needsCode.1", "The chat with Claude works through the official Claude Code and your Anthropic API key. Claude Code is installed with Anthropic's official installer")
                + L.T("agents.claude.needsCode.2", "in a terminal tab; after that come back here."), L.T("agents.claude.installCode", "Install Claude Code"));
        }

        if (VersionOf(claude) is { } version && version < MinClaudeCode)
        {
            return new AgentSetupInfo(false, L.T("agents.claude.update.title", "Update Claude Code"),
                L.T("agents.claude.update.text", "You have Claude Code {0}, the adapter needs {1} or newer. Update it with “claude update” in a terminal and open the panel again.", version, MinClaudeCode));
        }

        var parts = new List<string>();
        if (!_installer.Node.IsInstalled)
        {
            parts.Add(L.T("agents.setup.node", "Node.js for the IDE — about 30 MB, nodejs.org"));
        }

        if (!_installer.IsInstalled(Adapter))
        {
            parts.Add(L.T("agents.claude.adapter.1", "the Claude adapter — about {0} MB, npm: {1} (Apache-2.0) and the Claude Agent SDK by Anthropic", AdapterSize >> 20, AdapterPackage)
                      + L.T("agents.claude.adapter.2", "(not an open license: used under Anthropic's terms, code.claude.com/docs/en/legal-and-compliance)"));
        }

        if (parts.Count > 0)
        {
            return new AgentSetupInfo(false, L.T("agents.claude.installAdapter", "Install the Claude Adapter"),
                L.T("agents.setup.downloads", "To be downloaded:\n• ") + string.Join("\n• ", parts) + L.T("agents.claude.codePresent", "\n\nClaude Code is already here: {0} — it is the one that runs. Everything goes into the IDE's folder, the system does not change.", claude),
                L.T("agents.setup.install", "Install"));
        }

        return HasApiKey ? AgentSetupInfo.Ready : new AgentSetupInfo(false, NeedsApiKey: true);
    }

    public async Task<string?> InstallAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (_findClaudeCode() is null)
        {
            _installClaudeCode?.Invoke();
            return L.T("agents.claude.codeInstalling", "Claude Code is installed with the official installer (the banner above the editor). When it is installed, click “Retry”.");
        }

        if (await NodeSetup.EnsureAsync(_installer, progress, cancellationToken) is { } nodeError)
        {
            return nodeError;
        }

        if (!_installer.IsInstalled(Adapter))
        {
            progress?.Report(L.T("agents.claude.installingAdapter", "Installing the Claude adapter ({0} {1})…", AdapterPackage, AdapterVersion));
            if (await _installer.InstallAsync(Adapter, cancellationToken) is { } error)
            {
                return L.T("agents.claude.adapterFailed", "the Claude adapter was not installed:") + error;
            }
        }

        return null;
    }

    /// <summary>Node with the adapter; the key, Claude's own settings folder and the user's Claude Code in its environment.</summary>
    public (AgentLaunch? Launch, string? Problem) Launch()
    {
        if (_findClaudeCode() is not { } claude)
        {
            return (null, L.T("agents.claude.codeNotFound", "Claude Code was not found"));
        }

        if (_secrets.Get(ApiKeySecret) is not { Length: > 0 } key)
        {
            return (null, L.T("agents.claude.noKey", "no Anthropic API key"));
        }

        var (launch, problem) = _installer.FindLaunch(Adapter);
        if (launch is null)
        {
            return (null, problem ?? L.T("agents.claude.adapterMissing", "the Claude adapter is not installed"));
        }

        Directory.CreateDirectory(_configFolder);
        return (new AgentLaunch(launch.FileName, launch.Arguments, Environment(key, _configFolder, claude)), null);
    }

    /// <summary>What the adapter gets on top of the IDE's environment (separate for tests).</summary>
    public static Dictionary<string, string> Environment(string apiKey, string configFolder, string claudeCode) => new()
    {
        ["ANTHROPIC_API_KEY"] = apiKey,
        ["CLAUDE_CONFIG_DIR"] = configFolder,
        ["CLAUDE_CODE_EXECUTABLE"] = claudeCode,
    };

    /// <summary>"2.1.333 (Claude Code)" → 2.1.333.</summary>
    public static Version? ParseVersion(string output)
    {
        var first = output.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        return first.Length > 0 && Version.TryParse(first[0], out var version) ? version : null;
    }

    private Version? VersionOf(string program)
    {
        DateTime stamp;
        try
        {
            stamp = File.GetLastWriteTimeUtc(program);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        lock (_versions)
        {
            if (_versions.TryGetValue((program, stamp), out var known))
            {
                return known;
            }
        }

        var version = _readVersion(program);
        lock (_versions)
        {
            _versions[(program, stamp)] = version;
        }

        return version;
    }

    /// <summary>Runs "claude --version" (5 s at most); null when it does not answer.</summary>
    private static Version? ReadVersion(string program)
    {
        var isScript = program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
        var start = new ProcessStartInfo(isScript ? Path.Combine(System.Environment.SystemDirectory, "cmd.exe") : program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (isScript)
        {
            start.ArgumentList.Add("/d");
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add(program);
        }

        start.ArgumentList.Add("--version");
        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            return ParseVersion(output.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
