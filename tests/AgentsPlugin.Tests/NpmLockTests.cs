using AgentsPlugin.Setup;
using Atoll.Core.Languages;

namespace AgentsPlugin.Tests;

/// <summary>docs/SECURITY.md, S6: the agents this plugin installs from npm come from its own locks.</summary>
public class AgentNpmLockTests
{
    /// <summary>Packages with an install script checked to work without it (scripts do not run).</summary>
    private static readonly string[] ReviewedInstallScripts = [];

    public static TheoryData<string> Definitions() => new() { "codex-acp", "codex", "claude-agent-acp" };

    private static ServerDefinition Definition(string id) => id switch
    {
        "codex-acp" => CodexSetup.Adapter,
        "codex" => CodexSetup.Codex,
        _ => ClaudeSetup.Adapter,
    };

    [Theory]
    [MemberData(nameof(Definitions))]
    public void Every_npm_agent_is_locked(string id)
    {
        var npm = Definition(id).Npm!;

        Assert.True(File.Exists(npm.LockPath), $"{id}: {npm.LockPath} is missing (make it with tools/lock_servers.py)");
        var npmLock = NpmLock.Load(npm.LockPath!).Lock!;
        var problems = npmLock.Problems(npm);
        Assert.True(problems.Count == 0, $"{id}: {string.Join("; ", problems)} — run tools/lock_servers.py");
        var unreviewed = npmLock.PackagesWithInstallScripts
            .Where(p => !ReviewedInstallScripts.Any(r => p.EndsWith("node_modules/" + r, StringComparison.Ordinal)))
            .ToList();
        Assert.True(unreviewed.Count == 0, $"{id}: install scripts not checked yet: {string.Join(", ", unreviewed)}");
        Assert.Contains("lock-" + npmLock.Hash, Definition(id).InstallKey);
    }
}
