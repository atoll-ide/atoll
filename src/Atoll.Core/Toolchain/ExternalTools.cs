using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;

namespace Atoll.Core.Toolchain;

/// <summary>A program the IDE uses to build or run code (python, node, cmake…).</summary>
public sealed record ToolSpec(string Id, string Name, IReadOnlyList<string> Executables, string VersionArgs, string Purpose);

/// <summary>Where a tool was found and the version it reported.</summary>
public sealed record ToolInfo(ToolSpec Spec, string? Path, string? Version, ToolProblem Problem = ToolProblem.None)
{
    public bool IsUsable => Path is not null && Problem == ToolProblem.None;
}

public enum ToolProblem
{
    None,
    NotFound,
    /// <summary>Found, but `--version` failed or did not answer.</summary>
    DoesNotStart,
    /// <summary>Only the Microsoft Store alias (WindowsApps\python.exe) that offers to install Python.</summary>
    StoreAlias,
}

public static class ExternalTools
{
    public static IReadOnlyList<ToolSpec> Known { get; } = new[]
    {
        new ToolSpec("python", "Python", new[] { "python.exe", "py.exe" }, "--version", L.T("tools.purpose.py", "running .py")),
        new ToolSpec("node", "Node.js", new[] { "node.exe" }, "--version", L.T("tools.purpose.js", "running .js")),
        new ToolSpec("php", "PHP", new[] { "php.exe" }, "--version", L.T("tools.purpose.php", "running .php")),
        new ToolSpec("pwsh", "PowerShell 7", new[] { "pwsh.exe" }, "--version", L.T("tools.purpose.ps1", "running .ps1")),
        new ToolSpec("cmake", "CMake", new[] { "cmake.exe" }, "--version", L.T("tools.purpose.cppBuild", "building C++")),
        new ToolSpec("ninja", "Ninja", new[] { "ninja.exe" }, "--version", L.T("tools.purpose.cppBuild", "building C++")),
        new ToolSpec("clangd", "clangd", new[] { "clangd.exe" }, "--version", L.T("tools.purpose.cppHints", "C++ code intelligence")),
        new ToolSpec("git", "Git", new[] { "git.exe" }, "--version", "git"),
    };

    /// <summary>
    /// Every place to look for a tool: PATH first, then copies that come with Visual Studio
    /// (CMake, Ninja and clangd are optional VS components).
    /// </summary>
    public static IEnumerable<string> Candidates(ToolSpec spec, ToolchainLookup lookup, IEnumerable<VsInstance> instances)
    {
        foreach (var exe in spec.Executables)
        {
            foreach (var path in lookup.FindAllOnPath(exe))
            {
                yield return path;
            }
        }

        foreach (var vs in instances)
        {
            var cmakeRoot = Path.Combine(vs.Path, "Common7", "IDE", "CommonExtensions", "Microsoft", "CMake");
            var path = spec.Id switch
            {
                "cmake" => Path.Combine(cmakeRoot, "CMake", "bin", "cmake.exe"),
                "ninja" => Path.Combine(cmakeRoot, "Ninja", "ninja.exe"),
                "clangd" => Path.Combine(vs.Path, "VC", "Tools", "Llvm", lookup.Architecture == System.Runtime.InteropServices.Architecture.Arm64 ? "ARM64" : "x64", "bin", "clangd.exe"),
                _ => null,
            };
            if (path is not null && lookup.FileExists(path))
            {
                yield return path;
            }
        }
    }

    public static async Task<ToolInfo> FindAsync(ToolSpec spec, ToolchainLookup lookup, IEnumerable<VsInstance> instances, CancellationToken cancel = default)
    {
        // The Store alias is a placeholder, so a real install later on PATH wins over it.
        var all = Candidates(spec, lookup, instances).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var ordered = all.Where(p => !IsStoreAlias(p)).Concat(all.Where(IsStoreAlias)).ToList();
        if (ordered.Count == 0)
        {
            return new ToolInfo(spec, null, null, ToolProblem.NotFound);
        }

        foreach (var path in ordered)
        {
            var output = await lookup.Run(path, spec.VersionArgs, TimeSpan.FromSeconds(5), cancel).ConfigureAwait(false);
            if (output is { ExitCode: 0 } && ParseVersion(output.Output) is { } version)
            {
                return new ToolInfo(spec, path, version);
            }
        }

        var first = ordered[0];
        return new ToolInfo(spec, first, null, IsStoreAlias(first) ? ToolProblem.StoreAlias : ToolProblem.DoesNotStart);
    }

    public static Task<ToolInfo[]> FindAllAsync(ToolchainLookup lookup, IEnumerable<VsInstance> instances, CancellationToken cancel = default)
    {
        var list = instances.ToList();
        return Task.WhenAll(Known.Select(spec => FindAsync(spec, lookup, list, cancel)));
    }

    public static bool IsStoreAlias(string path) =>
        path.Contains(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    private static readonly Regex VersionPattern = new(@"\d+\.\d+(\.\d+)?([.\-+][0-9A-Za-z.\-]+)?", RegexOptions.Compiled);

    /// <summary>First version-looking word of the output: "Python 3.13.1" → "3.13.1", "v22.11.0" → "22.11.0".</summary>
    public static string? ParseVersion(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            if (VersionPattern.Match(line) is { Success: true } match)
            {
                return match.Value.TrimEnd('.');
            }
        }

        return null;
    }
}
