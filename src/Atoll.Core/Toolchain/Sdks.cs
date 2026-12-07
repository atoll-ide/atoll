using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Atoll.Core.Toolchain;

/// <summary>Windows SDK versions (Windows Kits\10) that have headers and libraries installed.</summary>
public sealed record WindowsSdk(string Root, IReadOnlyList<string> Versions);

/// <summary>.NET SDKs next to dotnet.exe.</summary>
public sealed record DotnetSdks(string Dotnet, IReadOnlyList<string> Versions);

public static class SdkLocator
{
    /// <summary>
    /// Windows Kits 10 root (registry, then the usual place). A version counts when it has
    /// Include\&lt;ver&gt;\um\Windows.h and Lib\&lt;ver&gt;\um: an SDK with only tools cannot build.
    /// </summary>
    public static WindowsSdk? FindWindowsSdk(ToolchainLookup lookup)
    {
        var roots = new List<string>();
        if (lookup.KitsRootFromRegistry() is { Length: > 0 } fromRegistry)
        {
            roots.Add(fromRegistry);
        }

        var x86 = lookup.GetEnvironment("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
        roots.Add(Path.Combine(x86, "Windows Kits", "10"));

        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var versions = ToolchainLookup.NewestFirst(lookup.GetDirectories(Path.Combine(root, "Include")))
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(v => v.StartsWith("10.", StringComparison.Ordinal)
                            && lookup.FileExists(Path.Combine(root, "Include", v, "um", "Windows.h"))
                            && lookup.DirectoryExists(Path.Combine(root, "Lib", v, "um")))
                .ToList();
            if (versions.Count > 0)
            {
                return new WindowsSdk(root, versions);
            }
        }

        return null;
    }

    /// <summary>
    /// dotnet.exe from DOTNET_ROOT, PATH or Program Files; SDKs are the version-named folders in
    /// its sdk\ folder that contain dotnet.dll (the same list `dotnet --list-sdks` prints, without
    /// starting a process).
    /// </summary>
    public static DotnetSdks? FindDotnet(ToolchainLookup lookup)
    {
        var candidates = new List<string>();
        if (lookup.GetEnvironment("DOTNET_ROOT") is { Length: > 0 } root)
        {
            candidates.Add(Path.Combine(root, "dotnet.exe"));
        }

        candidates.AddRange(lookup.FindAllOnPath("dotnet.exe"));
        if (lookup.GetEnvironment("ProgramFiles") is { } programFiles)
        {
            candidates.Add(Path.Combine(programFiles, "dotnet", "dotnet.exe"));
        }

        foreach (var dotnet in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!lookup.FileExists(dotnet) || Path.GetDirectoryName(dotnet) is not { } folder)
            {
                continue;
            }

            var versions = ToolchainLookup.NewestFirst(lookup.GetDirectories(Path.Combine(folder, "sdk")))
                .Where(d => lookup.FileExists(Path.Combine(d, "dotnet.dll")))
                .Select(Path.GetFileName)
                .OfType<string>()
                .ToList();
            return new DotnetSdks(dotnet, versions);
        }

        return null;
    }
}
