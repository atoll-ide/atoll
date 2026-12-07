using System;
using System.IO;
using System.Linq;
using Atoll.Core.Running;
using Atoll.Core.Toolchain;
using Xunit;

namespace Atoll.Core.Tests;

/// <summary>Configurations the IDE finds in a project: CMake (with presets), Visual Studio solutions.</summary>
public sealed class ProjectConfigurationsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"atoll-project-{Guid.NewGuid():N}");

    public ProjectConfigurationsTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void NothingKnown_NoConfigurations() => Assert.Empty(ProjectConfigurations.Detect(_dir, CppCompilers.Free));

    [Fact]
    public void CMake_ConfigureAndBuild_WithTheDefaultCompiler()
    {
        File.WriteAllText(Path.Combine(_dir, "CMakeLists.txt"), "project(x)");

        var free = ProjectConfigurations.Detect(_dir, CppCompilers.Free);
        Assert.Equal(new[] { ProjectConfigurations.CMakeConfigure, ProjectConfigurations.CMakeBuild }, free.Select(c => c.Name));
        Assert.All(free, c => Assert.True(c.IsBuiltIn));
        Assert.Contains("-DCMAKE_CXX_COMPILER=clang++", free[0].Args);
        Assert.Contains("-DCMAKE_EXPORT_COMPILE_COMMANDS=ON", free[0].Args);
        Assert.Equal(ProjectConfigurations.CMakeConfigure, free[1].Before);

        Assert.Contains("-DCMAKE_CXX_COMPILER=cl", ProjectConfigurations.Detect(_dir, CppCompilers.Msvc)[0].Args);
        Assert.DoesNotContain(ProjectConfigurations.Detect(_dir, null)[0].Args, a => a.StartsWith("-DCMAKE_CXX_COMPILER", StringComparison.Ordinal));

        var plan = RunPlanner.ForConfiguration(new RunFile { Configurations = free }, ProjectConfigurations.CMakeBuild, new RunContext(null, _dir));
        Assert.Equal(new[] { "cmake", "cmake" }, plan.Steps.Select(s => s.Program));
        Assert.Equal(RunCompiler.Default, plan.Compiler);
        Assert.Equal($@"{_dir}\build", plan.Steps[1].Arguments[1]);
    }

    [Fact]
    public void CMake_Presets()
    {
        File.WriteAllText(Path.Combine(_dir, "CMakeLists.txt"), "project(x)");
        File.WriteAllText(Path.Combine(_dir, "CMakePresets.json"), """
            {
              "version": 6,
              "configurePresets": [
                { "name": "base", "hidden": true },
                { "name": "x64-debug", "inherits": "base" },
                { "name": "clang-release", "inherits": "base" },
              ],
              "buildPresets": [ { "name": "build-x64-debug", "configurePreset": "x64-debug" } ]
            }
            """);

        Assert.Equal(new[] { ("x64-debug", (string?)"build-x64-debug"), ("clang-release", (string?)null) }, ProjectConfigurations.Presets(_dir));
        var names = ProjectConfigurations.Detect(_dir, CppCompilers.Free).Select(c => c.Name).ToList();
        Assert.Contains("CMake (x64-debug): собрать", names);
        Assert.Contains("CMake (clang-release): настроить", names);
        Assert.DoesNotContain("CMake (clang-release): собрать", names); // no build preset for it
        Assert.DoesNotContain(names, n => n.Contains("base", StringComparison.Ordinal));

        var build = ProjectConfigurations.Detect(_dir, null).Single(c => c.Name == "CMake (x64-debug): собрать");
        Assert.Equal(new[] { "--build", "--preset", "build-x64-debug" }, build.Args);
        Assert.Equal(RunCompiler.Preset, build.Compiler);

        File.WriteAllText(Path.Combine(_dir, "CMakePresets.json"), "{ broken");
        Assert.Empty(ProjectConfigurations.Presets(_dir));
    }

    [Fact]
    public void Solutions_CppNeedsMsvc_DotnetOtherwise()
    {
        File.WriteAllText(Path.Combine(_dir, "Game.sln"), "Project(\"{8BC9CEB8}\") = \"Game\", \"Game\\Game.vcxproj\", \"{1}\"");
        var cpp = Assert.Single(ProjectConfigurations.Detect(_dir, CppCompilers.Free));
        Assert.Equal("MSBuild: собрать Game.sln", cpp.Name);
        Assert.Equal("msbuild", cpp.Command);
        Assert.Equal(RunCompiler.Msvc, cpp.Compiler);

        File.Delete(Path.Combine(_dir, "Game.sln"));
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), "<Solution><Project Path=\"App/App.csproj\" /></Solution>");
        var dotnet = Assert.Single(ProjectConfigurations.Detect(_dir, null));
        Assert.Equal("dotnet: собрать App.slnx", dotnet.Name);
        Assert.Equal(new[] { "build", Path.Combine(_dir, "App.slnx") }, dotnet.Args);
        Assert.Equal(RunCompiler.None, dotnet.Compiler);
    }

    [Fact]
    public void RunJson_ReplacesABuiltIn_AndCanBuildOnIt()
    {
        File.WriteAllText(Path.Combine(_dir, "CMakeLists.txt"), "project(x)");
        var user = new RunFile
        {
            Configurations =
            {
                new RunConfiguration { Name = ProjectConfigurations.CMakeConfigure, Command = "cmake", Args = { "--preset", "mine" } },
                new RunConfiguration { Name = "Run app", Command = @"${workspaceFolder}\build\app.exe", Before = ProjectConfigurations.CMakeBuild },
            },
        };
        var merged = RunPlanner.Merge(ProjectConfigurations.Detect(_dir, CppCompilers.Free), user);

        Assert.Single(merged.Configurations, c => c.Name == ProjectConfigurations.CMakeConfigure);
        var plan = RunPlanner.ForConfiguration(merged, "Run app", new RunContext(null, _dir));
        Assert.Equal(new[] { ProjectConfigurations.CMakeConfigure, ProjectConfigurations.CMakeBuild, "Run app" }, plan.Steps.Select(s => s.Title));
        Assert.Equal(new[] { "--preset", "mine" }, plan.Steps[0].Arguments); // the user's own configure
        Assert.Equal(RunCompiler.Default, plan.Compiler); // the build in the chain needs the compiler's environment
    }
}
