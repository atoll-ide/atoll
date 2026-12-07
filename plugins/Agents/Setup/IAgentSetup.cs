using System;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Languages.Lsp;
using Atoll.Core.Localization;

namespace AgentsPlugin.Setup;

/// <summary>
/// What the chat shows before an agent can run: ready, or a title, what is missing (sizes, licenses) and the
/// button that gets it. <see cref="NeedsApiKey"/>: everything is installed, the user's API key is missing.
/// </summary>
public sealed record AgentSetupInfo(bool IsReady, string? Title = null, string? Text = null, string? Button = null, bool NeedsApiKey = false)
{
    public static AgentSetupInfo Ready { get; } = new(true);
}

/// <summary>One agent the chat can talk to (Codex, Claude): finding, installing and starting its ACP adapter.</summary>
public interface IAgentSetup
{
    /// <summary>"codex", "claude": remembered as the user's choice.</summary>
    string Id { get; }

    /// <summary>"Codex", "Claude".</summary>
    string Name { get; }

    /// <summary>A line for the agent menu: how it is paid for.</summary>
    string Description { get; }

    /// <summary>The adapter reports what is left of a subscription ("/status", Codex).</summary>
    bool HasPlanLimits { get; }

    /// <summary>
    /// The agent's own sign-in may be offered (Codex: ChatGPT in the browser). False for Claude: a third-party
    /// product may not offer claude.ai sign-in, only an API key (CLAUDE.md, "ИИ-чат").
    /// </summary>
    bool SignsInWithAgent { get; }

    /// <summary>What is missing; may start a program to read its version (call off the UI thread).</summary>
    AgentSetupInfo Inspect();

    /// <summary>Gets what <see cref="Inspect"/> said is missing; null on success, otherwise what went wrong.</summary>
    Task<string?> InstallAsync(IProgress<string>? progress, CancellationToken cancellationToken);

    /// <summary>How to start the adapter, or why it cannot start yet.</summary>
    (AgentLaunch? Launch, string? Problem) Launch();
}

/// <summary>An agent that works with the user's API key (kept in the OS credential store, never in files).</summary>
public interface IApiKeyAgent
{
    bool HasApiKey { get; }

    void SetApiKey(string key);

    void DeleteApiKey();
}

/// <summary>Node.js for the adapters: the IDE's own, shared with the language servers.</summary>
internal static class NodeSetup
{
    /// <summary>Installs the latest Node.js LTS into the IDE when it has none; null on success.</summary>
    public static async Task<string?> EnsureAsync(ServerInstaller installer, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (installer.Node.IsInstalled)
        {
            return null;
        }

        progress?.Report(L.T("agents.node.findingLatest", "Finding the latest Node.js version…"));
        NodeRelease release;
        try
        {
            (release, _) = await NodeRuntime.FindLatestAsync(VerifiedDownload.Http, cancellationToken);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or System.IO.InvalidDataException or PlatformNotSupportedException)
        {
            return L.T("agents.node.versionFailed", "could not find out the Node.js version:") + ex.Message;
        }

        progress?.Report(L.T("agents.node.downloading", "Downloading Node.js {0}…", release.Version));
        return await installer.Node.InstallAsync(VerifiedDownload.Http, release, cancellationToken) is { } error
            ? L.T("agents.node.failed", "Node.js was not installed:") + error
            : null;
    }
}
