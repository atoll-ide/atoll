using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Atoll.Core.Toolchain;

public enum ToolSource
{
    /// <summary>Neither the IDE nor the machine has a usable copy.</summary>
    Missing,
    /// <summary>The IDE's own copy in %APPDATA%\Atoll\tools.</summary>
    Ide,
    /// <summary>A copy on the machine (PATH, Visual Studio) that is new enough.</summary>
    System,
}

/// <summary>
/// Where a plugin's tool comes from. <see cref="SystemCopy"/> is what the machine has even when it is
/// too old or does not start (shown to the user next to the offer to install).
/// </summary>
public sealed record ToolStatus(ToolDefinition Definition, ToolSource Source, string? Path, string? Version, ToolInfo? SystemCopy)
{
    public bool IsUsable => Source != ToolSource.Missing;

    /// <summary>The machine has the tool, but older than the plugin needs.</summary>
    public bool SystemTooOld => SystemCopy is { IsUsable: true } copy && !VersionComparer.IsAtLeast(copy.Version, Definition.MinVersion);

    /// <summary>The IDE can download it for this machine.</summary>
    public bool CanInstall => Definition.CanDownload;
}

public static class ToolResolver
{
    /// <summary>
    /// The machine's lookup with the PATH the IDE was started with: the IDE's own tools (put at the
    /// front of the process PATH) must not count as "the machine has it".
    /// </summary>
    public static ToolchainLookup SystemLookup()
    {
        var system = ToolchainLookup.System;
        return new ToolchainLookup
        {
            FileExists = system.FileExists,
            DirectoryExists = system.DirectoryExists,
            GetDirectories = system.GetDirectories,
            GetEnvironment = name => string.Equals(name, "PATH", StringComparison.OrdinalIgnoreCase)
                ? ToolEnvironment.OriginalPath
                : system.GetEnvironment(name),
            Run = system.Run,
            KitsRootFromRegistry = system.KitsRootFromRegistry,
            Architecture = system.Architecture,
        };
    }

    /// <summary>
    /// The IDE's copy wins (the user installed it on purpose); otherwise a machine copy that starts and
    /// is at least <see cref="ToolDefinition.MinVersion"/>.
    /// </summary>
    public static async Task<ToolStatus> ResolveAsync(ToolDefinition definition, ToolStore store, ToolchainLookup machine,
        IEnumerable<VsInstance>? visualStudio = null, CancellationToken cancel = default)
    {
        var system = await ExternalTools.FindAsync(definition.ToSpec(), machine, visualStudio ?? Array.Empty<VsInstance>(), cancel)
            .ConfigureAwait(false);
        var systemCopy = system.Problem == ToolProblem.NotFound ? null : system;

        if (store.Find(definition) is { } own)
        {
            return new ToolStatus(definition, ToolSource.Ide, own.Executable, own.Version, systemCopy);
        }

        // Another version of the IDE's own copy is still better than nothing when it is new enough.
        if (store.Installed().FirstOrDefault(t => string.Equals(t.Id, definition.Id, StringComparison.OrdinalIgnoreCase)) is { } other
            && VersionComparer.IsAtLeast(other.Version, definition.MinVersion))
        {
            return new ToolStatus(definition, ToolSource.Ide, other.Executable, other.Version, systemCopy);
        }

        if (system.IsUsable && VersionComparer.IsAtLeast(system.Version, definition.MinVersion))
        {
            return new ToolStatus(definition, ToolSource.System, system.Path, system.Version, systemCopy);
        }

        return new ToolStatus(definition, ToolSource.Missing, null, null, systemCopy);
    }
}
