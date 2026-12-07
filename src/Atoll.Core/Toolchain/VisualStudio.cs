using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Atoll.Core.Toolchain;

/// <summary>An installed Visual Studio or Build Tools, as vswhere describes it, plus what was found inside.</summary>
public sealed record VsInstance(
    string Name,
    string Version,
    string Path,
    string ProductId,
    bool IsComplete,
    bool IsPrerelease)
{
    /// <summary>Build Tools for Visual Studio (no IDE), as opposed to Community/Professional/Enterprise.</summary>
    public bool IsBuildTools => ProductId.EndsWith(".BuildTools", StringComparison.OrdinalIgnoreCase);

    /// <summary>Newest MSVC toolset inside, or null when the C++ workload is not installed.</summary>
    public MsvcToolset? Msvc { get; init; }

    /// <summary>MSBuild.exe for the host architecture, or null.</summary>
    public string? MsBuild { get; init; }

    /// <summary>VC\Auxiliary\Build\vcvarsall.bat, or null.</summary>
    public string? VcVarsAll { get; init; }
}

/// <summary>One MSVC version under VC\Tools\MSVC: the compiler for the host architecture.</summary>
public sealed record MsvcToolset(string Version, string Compiler);

/// <summary>Finds Visual Studio and Build Tools through vswhere, then looks inside each for MSVC and MSBuild.</summary>
public static class VisualStudioLocator
{
    /// <summary>vswhere is installed with the Visual Studio Installer at a fixed place (since VS 2017 15.2).</summary>
    public static string? VsWherePath(ToolchainLookup lookup)
    {
        var x86 = lookup.GetEnvironment("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
        var path = System.IO.Path.Combine(x86, "Microsoft Visual Studio", "Installer", "vswhere.exe");
        return lookup.FileExists(path) ? path : null;
    }

    public static async Task<IReadOnlyList<VsInstance>> FindAsync(ToolchainLookup lookup, CancellationToken cancel = default)
    {
        if (VsWherePath(lookup) is not { } vswhere)
        {
            return Array.Empty<VsInstance>();
        }

        // -products * also finds Build Tools; -all keeps incomplete ones so we can say they need repair.
        var output = await lookup.Run(vswhere, "-all -prerelease -products * -format json -utf8 -nologo", TimeSpan.FromSeconds(15), cancel)
            .ConfigureAwait(false);
        if (output is null || output.ExitCode != 0)
        {
            return Array.Empty<VsInstance>();
        }

        return Parse(output.Output).Select(i => Inspect(i, lookup)).ToList();
    }

    /// <summary>Reads vswhere's JSON array; broken entries are skipped.</summary>
    public static IReadOnlyList<VsInstance> Parse(string json)
    {
        var result = new List<VsInstance>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var path = Str(item, "installationPath");
                if (path is null)
                {
                    continue;
                }

                var name = Str(item, "displayName") ?? Str(item, "installationName") ?? "Visual Studio";
                result.Add(new VsInstance(
                    name,
                    Str(item, "installationVersion") ?? "",
                    path,
                    Str(item, "productId") ?? "",
                    Bool(item, "isComplete") ?? true,
                    Bool(item, "isPrerelease") ?? false));
            }
        }
        catch (JsonException)
        {
            // vswhere printed something else: treat as nothing found
        }

        // Newest first, so the default pick is the latest complete one.
        return result
            .OrderByDescending(i => Version.TryParse(i.Version, out var v) ? v : new Version(0, 0))
            .ToList();
    }

    /// <summary>Looks inside an installation for MSVC, MSBuild and vcvarsall.</summary>
    public static VsInstance Inspect(VsInstance instance, ToolchainLookup lookup)
    {
        var (host, target) = HostFolders(lookup.Architecture);
        MsvcToolset? msvc = null;
        foreach (var dir in ToolchainLookup.NewestFirst(lookup.GetDirectories(System.IO.Path.Combine(instance.Path, "VC", "Tools", "MSVC"))))
        {
            var cl = System.IO.Path.Combine(dir, "bin", host, target, "cl.exe");
            if (lookup.FileExists(cl))
            {
                msvc = new MsvcToolset(System.IO.Path.GetFileName(dir), cl);
                break;
            }
        }

        var msbuildBin = System.IO.Path.Combine(instance.Path, "MSBuild", "Current", "Bin");
        var msbuildCandidates = lookup.Architecture switch
        {
            Architecture.Arm64 => new[] { System.IO.Path.Combine(msbuildBin, "arm64", "MSBuild.exe"), System.IO.Path.Combine(msbuildBin, "MSBuild.exe") },
            Architecture.X64 => new[] { System.IO.Path.Combine(msbuildBin, "amd64", "MSBuild.exe"), System.IO.Path.Combine(msbuildBin, "MSBuild.exe") },
            _ => new[] { System.IO.Path.Combine(msbuildBin, "MSBuild.exe") },
        };

        var vcvars = System.IO.Path.Combine(instance.Path, "VC", "Auxiliary", "Build", "vcvarsall.bat");
        return instance with
        {
            Msvc = msvc,
            MsBuild = msbuildCandidates.FirstOrDefault(lookup.FileExists),
            VcVarsAll = lookup.FileExists(vcvars) ? vcvars : null,
        };
    }

    /// <summary>vcvarsall argument for building native code for this machine.</summary>
    public static string VcVarsArchitecture(Architecture architecture) => architecture switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => "x64",
    };

    private static (string Host, string Target) HostFolders(Architecture architecture) => architecture switch
    {
        Architecture.Arm64 => ("Hostarm64", "arm64"),
        Architecture.X86 => ("Hostx86", "x86"),
        _ => ("Hostx64", "x64"),
    };

    private static string? Str(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } s ? s : null;

    private static bool? Bool(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
}
