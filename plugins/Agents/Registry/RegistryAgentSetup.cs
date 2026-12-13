using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AgentsPlugin.Setup;
using Atoll.Core.Languages;
using Atoll.Core.Localization;
using Atoll.Languages.Lsp;

namespace AgentsPlugin.Registry;

/// <summary>
/// An agent the user added from the ACP registry: installed into the IDE's folder like the language servers —
/// an npm package at the registry's exact version (with the IDE's Node.js), or the archive for this computer checked
/// against the registry's SHA-256 — and started with the registry's arguments. It signs in its own way (the
/// authentication methods it reports); the IDE neither sees nor keeps its credentials.
/// </summary>
public sealed class RegistryAgentSetup : IAgentSetup
{
    private const string PluginId = "agents";

    private readonly ServerInstaller _installer;

    public RegistryAgentSetup(ServerInstaller installer, RegistryAgent agent)
    {
        _installer = installer;
        Agent = agent;
        Definition = DefinitionOf(agent);
    }

    public RegistryAgent Agent { get; }

    /// <summary>How the shared installer gets it: an npm package or an archive per platform.</summary>
    public ServerDefinition Definition { get; }

    /// <summary>"reg-gemini": the registry's id with a prefix of its own, so it never meets the built-in agents' ids.</summary>
    public string Id => "reg-" + Agent.Id;

    public string Name => Agent.Name;

    public string Description => string.Join(" · ", new[] { Agent.Authors.Count > 0 ? string.Join(", ", Agent.Authors) : null, Agent.License }
        .Where(s => !string.IsNullOrWhiteSpace(s)));

    public bool HasPlanLimits => false;

    public bool SignsInWithAgent => true;

    public static ServerDefinition DefinitionOf(RegistryAgent agent)
    {
        var definition = new ServerDefinition
        {
            Id = "acp-" + agent.Id,
            Name = agent.Name,
            Languages = { "acp" },
            PluginId = PluginId,
        };
        if (agent.Npx is { } npx)
        {
            definition.Npm = new NpmServer { Packages = { npx.Package }, BinPackage = npx.Name };
        }
        else if (agent.Binary is { } binary && ArchiveServer.PlatformKey() is { } platform)
        {
            var archive = new ArchiveServer { Package = "acp-" + agent.Id, Version = agent.Version, Command = binary.Cmd };
            archive.Downloads[platform] = new ArchiveDownload { Url = binary.Archive, Sha256 = binary.Sha256 ?? "" };
            definition.Archive = archive;
        }

        return definition;
    }

    private bool NeedsNode => Agent.Npx is not null && !_installer.Node.IsInstalled;

    public AgentSetupInfo Inspect()
    {
        if (Agent.CannotInstall is { } why)
        {
            return new AgentSetupInfo(false, L.T("agents.registry.cannotTitle", "{0} Cannot Be Installed Here", Agent.Name), why);
        }

        if (!NeedsNode && _installer.IsInstalled(Definition))
        {
            return AgentSetupInfo.Ready;
        }

        var parts = new List<string>();
        if (NeedsNode)
        {
            parts.Add(L.T("agents.setup.node", "Node.js for the IDE — about 30 MB, nodejs.org"));
        }

        parts.Add(Agent.Npx is { } npx
            ? L.T("agents.registry.npm", "{0} — npm: {1} ({2})", Agent.Name, npx.Package, Agent.License ?? "?")
            : L.T("agents.registry.archive", "{0} {1} — {2} ({3}), checked against the registry's SHA-256", Agent.Name, Agent.Version,
                new Uri(Agent.Binary!.Archive).Host, Agent.License ?? "?"));
        var by = Agent.Authors.Count > 0 ? string.Join(", ", Agent.Authors) : "?";
        return new AgentSetupInfo(false, L.T("agents.registry.installTitle", "Install {0}", Agent.Name),
            L.T("agents.setup.downloads", "To be downloaded:\n• ") + string.Join("\n• ", parts)
            + L.T("agents.registry.terms", "\n\nMade by {0}, not by Atoll: it works under its own license and terms, and signs in its own way.", by)
            + L.T("agents.setup.intoIde", "\n\nEverything goes into the IDE's folder, the system does not change."),
            L.T("agents.setup.install", "Install"));
    }

    public async Task<string?> InstallAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (Agent.CannotInstall is { } why)
        {
            return why;
        }

        if (NeedsNode && await NodeSetup.EnsureAsync(_installer, progress, cancellationToken) is { } nodeError)
        {
            return nodeError;
        }

        progress?.Report(L.T("agents.registry.installing", "Installing {0} {1}…", Agent.Name, Agent.Version));
        return await _installer.InstallAsync(Definition, cancellationToken) is { } error
            ? L.T("agents.registry.failed", "{0} was not installed:", Agent.Name) + " " + error
            : null;
    }

    public (AgentLaunch? Launch, string? Problem) Launch()
    {
        if (!_installer.IsInstalled(Definition))
        {
            return (null, L.T("agents.registry.notInstalled", "{0} is not installed", Agent.Name));
        }

        if (Agent.Npx is { } npx)
        {
            var (launch, problem) = _installer.FindLaunch(Definition);
            return launch is null
                ? (null, problem ?? L.T("agents.registry.noProgram", "the program of {0} was not found", Agent.Name))
                : (new AgentLaunch(launch.FileName, [.. launch.Arguments, .. npx.Args], npx.Env), null);
        }

        var binary = Agent.Binary!;
        if (ProgramIn(_installer.FolderOf(Definition), binary.Cmd) is not { } program)
        {
            return (null, L.T("agents.registry.noProgram", "the program of {0} was not found", Agent.Name));
        }

        // A .cmd or .bat (Cursor's agent) runs through cmd /c: Windows does not start those directly.
        if (OperatingSystem.IsWindows() && Path.GetExtension(program).ToLowerInvariant() is ".cmd" or ".bat")
        {
            return (new AgentLaunch(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/c", program, .. binary.Args], binary.Env), null);
        }

        return (new AgentLaunch(program, binary.Args, binary.Env), null);
    }

    /// <summary>
    /// The program inside the unpacked archive. The registry's path is as in the archive ("./goose-package\goose.exe"),
    /// while the installer unpacks an archive with one top folder without it: tried as given, without its first
    /// folder, with ".exe", and at last by its file name anywhere inside.
    /// </summary>
    public static string? ProgramIn(string folder, string cmd)
    {
        var relative = cmd.Replace('\\', '/');
        while (relative.StartsWith("./", StringComparison.Ordinal))
        {
            relative = relative[2..];
        }

        var candidates = new List<string> { relative };
        if (relative.IndexOf('/') is var slash and > 0)
        {
            candidates.Add(relative[(slash + 1)..]);
        }

        foreach (var candidate in candidates.ToList())
        {
            if (OperatingSystem.IsWindows() && !Path.HasExtension(candidate))
            {
                candidates.Add(candidate + ".exe");
            }
        }

        foreach (var candidate in candidates)
        {
            var path = Path.GetFullPath(Path.Combine(folder, candidate.Replace('/', Path.DirectorySeparatorChar)));
            if (path.StartsWith(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            {
                return path;
            }
        }

        var name = Path.GetFileName(relative);
        try
        {
            return Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories).FirstOrDefault()
                  ?? (OperatingSystem.IsWindows() && !Path.HasExtension(name)
                      ? Directory.EnumerateFiles(folder, name + ".exe", SearchOption.AllDirectories).FirstOrDefault()
                      : null)
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
