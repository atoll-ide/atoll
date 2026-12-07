using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Atoll.Core.Toolchain;

/// <summary>Everything found for building and running code on this machine.</summary>
public sealed record ToolchainReport(
    bool HasVsWhere,
    IReadOnlyList<VsInstance> VisualStudio,
    WindowsSdk? WindowsSdk,
    DotnetSdks? Dotnet,
    IReadOnlyList<ToolInfo> Tools,
    TimeSpan Elapsed)
{
    /// <summary>The installation used for C++: newest complete one that has MSVC and vcvarsall.</summary>
    public VsInstance? CppInstance =>
        VisualStudio.FirstOrDefault(i => i.IsComplete && i.Msvc is not null && i.VcVarsAll is not null);

    /// <summary>MSBuild for .vcxproj and old .csproj: from the C++ installation, else any.</summary>
    public string? MsBuild => CppInstance?.MsBuild ?? VisualStudio.FirstOrDefault(i => i.IsComplete && i.MsBuild is not null)?.MsBuild;

    public bool CanBuildCpp => CppInstance is not null && WindowsSdk is not null;

    public bool CanBuildDotnet => Dotnet is { Versions.Count: > 0 };

    public ToolInfo? Tool(string id) => Tools.FirstOrDefault(t => t.Spec.Id == id);
}

/// <summary>
/// Looks for Visual Studio / Build Tools (vswhere), MSVC, MSBuild, the Windows SDK, the .NET SDK
/// and the programs from <see cref="ExternalTools.Known"/>. Nothing runs at IDE start: the scan is
/// made when something needs it (the "Инструменты" page, a build).
/// </summary>
public static class ToolchainScanner
{
    public static async Task<ToolchainReport> ScanAsync(ToolchainLookup lookup, CancellationToken cancel = default)
    {
        var clock = Stopwatch.StartNew();
        var hasVsWhere = VisualStudioLocator.VsWherePath(lookup) is not null;
        var vs = await VisualStudioLocator.FindAsync(lookup, cancel).ConfigureAwait(false);
        var sdk = SdkLocator.FindWindowsSdk(lookup);
        var dotnet = SdkLocator.FindDotnet(lookup);
        var tools = await ExternalTools.FindAllAsync(lookup, vs, cancel).ConfigureAwait(false);
        return new ToolchainReport(hasVsWhere, vs, sdk, dotnet, tools, clock.Elapsed);
    }
}
