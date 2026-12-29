using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Atoll.Core.Toolchain;

namespace Atoll.Core.Running;

/// <summary>
/// Configurations the IDE offers by itself when it recognizes the project (the user writes nothing):
/// <list type="bullet">
/// <item>CMakeLists.txt — "CMake: configure" (Ninja, Debug, compile_commands.json for clangd, the default
/// compiler, into build/) and "CMake: build"; with CMakePresets.json also one pair per preset, the
/// preset naming its own compiler;</item>
/// <item>a .sln / .slnx — with C++ projects (.vcxproj) "MSBuild: build" in MSVC's environment, otherwise
/// "dotnet: build";</item>
/// <item>the scripts of package.json — "npm: dev" (see <see cref="PackageScripts"/>).</item>
/// </list>
/// A run.json configuration with the same name replaces one of these, and run.json ones can name them in "before".
/// </summary>
public static class ProjectConfigurations
{
    public const string CMakeConfigure = "CMake: configure";
    public const string CMakeBuild = "CMake: build";

    public static List<RunConfiguration> Detect(string root, string? compiler)
    {
        var found = new List<RunConfiguration>();
        if (File.Exists(Path.Combine(root, "CMakeLists.txt")))
        {
            AddCMake(found, root, compiler);
        }

        if (FirstSolution(root) is { } solution)
        {
            found.Add(SolutionBuild(solution));
        }

        found.AddRange(PackageScripts.Detect(root));
        foreach (var configuration in found)
        {
            configuration.IsBuiltIn = true;
        }

        return found;
    }

    private static void AddCMake(List<RunConfiguration> found, string root, string? compiler)
    {
        var configure = new RunConfiguration
        {
            Name = CMakeConfigure,
            Command = "cmake",
            Args =
            {
                "-S", "${workspaceFolder}", "-B", @"${workspaceFolder}\build", "-G", "Ninja",
                "-DCMAKE_BUILD_TYPE=Debug", "-DCMAKE_EXPORT_COMPILE_COMMANDS=ON",
            },
            Compiler = RunCompiler.Default,
        };

        // The compiler CMake looks for first is not necessarily the chosen one: name it. CMake starts over
        // by itself (a fresh cache) when the compiler of an existing build folder changes.
        if (compiler == CppCompilers.Free)
        {
            configure.Args.AddRange(new[] { "-DCMAKE_C_COMPILER=clang", "-DCMAKE_CXX_COMPILER=clang++" });
        }
        else if (compiler == CppCompilers.Msvc)
        {
            configure.Args.AddRange(new[] { "-DCMAKE_C_COMPILER=cl", "-DCMAKE_CXX_COMPILER=cl" });
        }

        found.Add(configure);
        found.Add(new RunConfiguration
        {
            Name = CMakeBuild,
            Command = "cmake",
            Args = { "--build", @"${workspaceFolder}\build" },
            Before = CMakeConfigure,
            Compiler = RunCompiler.Default,
        });

        foreach (var (preset, buildPreset) in Presets(root))
        {
            var configureName = $"CMake ({preset}): configure";
            found.Add(new RunConfiguration { Name = configureName, Command = "cmake", Args = { "--preset", preset }, Compiler = RunCompiler.Preset });
            if (buildPreset is not null)
            {
                found.Add(new RunConfiguration
                {
                    Name = $"CMake ({preset}): build",
                    Command = "cmake",
                    Args = { "--build", "--preset", buildPreset },
                    Before = configureName,
                    Compiler = RunCompiler.Preset,
                });
            }
        }
    }

    /// <summary>
    /// The visible configure presets of CMakePresets.json and CMakeUserPresets.json, each with the first
    /// build preset that uses it (or null). A broken file gives none.
    /// </summary>
    public static List<(string Configure, string? Build)> Presets(string root)
    {
        var configure = new List<string>();
        var build = new List<(string Name, string Configure)>();
        foreach (var file in new[] { "CMakePresets.json", "CMakeUserPresets.json" })
        {
            var path = Path.Combine(root, file);
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                foreach (var preset in Array(json.RootElement, "configurePresets"))
                {
                    if (Text(preset, "name") is { } name && !(preset.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True))
                    {
                        configure.Add(name);
                    }
                }

                foreach (var preset in Array(json.RootElement, "buildPresets"))
                {
                    if (Text(preset, "name") is { } name && Text(preset, "configurePreset") is { } of
                        && !(preset.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True))
                    {
                        build.Add((name, of));
                    }
                }
            }
            catch (JsonException)
            {
                // A broken presets file: CMake itself will say what is wrong when the user runs it.
            }
            catch (IOException)
            {
            }
        }

        return configure.Distinct(StringComparer.Ordinal)
            .Select(c => (c, build.FirstOrDefault(b => b.Configure == c).Name))
            .Select(p => (p.c, string.IsNullOrEmpty(p.Name) ? null : p.Name))
            .ToList();
    }

    /// <summary>The first solution in the project folder (.sln before .slnx, by name), or null.</summary>
    public static string? FirstSolution(string root)
    {
        try
        {
            return Directory.EnumerateFiles(root, "*.sln").Concat(Directory.EnumerateFiles(root, "*.slnx"))
                .Where(f => f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A solution with C++ projects is built by MSBuild with MSVC; one with only .NET projects by "dotnet build".</summary>
    public static RunConfiguration SolutionBuild(string solution)
    {
        string text;
        try
        {
            text = File.ReadAllText(solution);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            text = "";
        }

        var name = Path.GetFileName(solution);
        return text.Contains(".vcxproj", StringComparison.OrdinalIgnoreCase)
            ? new RunConfiguration
            {
                Name = $"MSBuild: build {name}",
                Command = "msbuild",
                Args = { solution, "/m", "/nologo", "/v:minimal", "/p:Configuration=Debug" },
                Compiler = RunCompiler.Msvc,
            }
            : new RunConfiguration { Name = $"dotnet: build {name}", Command = "dotnet", Args = { "build", solution } };
    }

    private static IEnumerable<JsonElement> Array(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray()
            : Enumerable.Empty<JsonElement>();

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
