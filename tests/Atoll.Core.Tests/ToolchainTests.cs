using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Atoll.Core.Toolchain;
using Xunit;

namespace Atoll.Core.Tests;

public class ToolchainTests
{
    /// <summary>A pretend machine: files, folders, PATH and programs with canned answers.</summary>
    private sealed class FakeMachine
    {
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Env { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["ProgramFiles(x86)"] = @"C:\PF86",
            ["ProgramFiles"] = @"C:\PF",
            ["PATHEXT"] = ".EXE;.CMD",
            ["PATH"] = "",
        };
        public Dictionary<string, Func<string, ProcessOutput?>> Programs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string File, string Args)> Started { get; } = new();
        public string? KitsRoot { get; set; }
        public Architecture Arch { get; set; } = Architecture.X64;

        public void AddFile(string path) => Files.Add(path);

        public void AddProgram(string path, Func<string, ProcessOutput?> run)
        {
            Files.Add(path);
            Programs[path] = run;
        }

        private bool DirExists(string path)
        {
            var prefix = path.TrimEnd('\\') + "\\";
            return Files.Any(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        public ToolchainLookup Lookup => new()
        {
            FileExists = Files.Contains,
            DirectoryExists = DirExists,
            GetDirectories = path =>
            {
                var prefix = path.TrimEnd('\\') + "\\";
                return Files.Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Select(f => f[prefix.Length..])
                    .Where(rest => rest.Contains('\\'))
                    .Select(rest => prefix + rest[..rest.IndexOf('\\')])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            },
            GetEnvironment = name => Env.TryGetValue(name, out var v) ? v : null,
            Run = (file, args, _, _) =>
            {
                Started.Add((file, args));
                return Task.FromResult(Programs.TryGetValue(file, out var run) ? run(args) : null);
            },
            KitsRootFromRegistry = () => KitsRoot,
            Architecture = Arch,
        };
    }

    private const string VsWhere = @"C:\PF86\Microsoft Visual Studio\Installer\vswhere.exe";
    private const string BuildTools = @"C:\PF86\Microsoft Visual Studio\2022\BuildTools";

    private static string VsJson(params (string Path, string Version, string Product, bool Complete)[] items) =>
        "[" + string.Join(",", items.Select(i =>
            $$"""{"installationPath":"{{i.Path.Replace("\\", "\\\\")}}","installationVersion":"{{i.Version}}","productId":"{{i.Product}}","displayName":"VS {{i.Version}}","isComplete":{{(i.Complete ? "true" : "false")}},"isPrerelease":false}""")) + "]";

    private static FakeMachine MachineWithBuildTools()
    {
        var m = new FakeMachine();
        m.AddProgram(VsWhere, _ => new ProcessOutput(0, VsJson((BuildTools, "17.14.36301.6", "Microsoft.VisualStudio.Product.BuildTools", true))));
        m.AddFile(BuildTools + @"\VC\Tools\MSVC\14.38.33130\bin\Hostx64\x64\cl.exe");
        m.AddFile(BuildTools + @"\VC\Tools\MSVC\14.44.35207\bin\Hostx64\x64\cl.exe");
        m.AddFile(BuildTools + @"\VC\Tools\MSVC\14.9.1\bin\Hostx64\x64\cl.exe");
        m.AddFile(BuildTools + @"\VC\Auxiliary\Build\vcvarsall.bat");
        m.AddFile(BuildTools + @"\MSBuild\Current\Bin\amd64\MSBuild.exe");
        m.AddFile(BuildTools + @"\MSBuild\Current\Bin\MSBuild.exe");
        return m;
    }

    [Fact]
    public void Parse_ReadsInstancesNewestFirst_AndSkipsBrokenOnes()
    {
        var json = """
            [
              {"installationPath":"C:\\VS\\2019","installationVersion":"16.11.5","productId":"Microsoft.VisualStudio.Product.Community","displayName":"Visual Studio Community 2019","isComplete":true},
              {"installationVersion":"17.0"},
              {"installationPath":"C:\\VS\\BT","installationVersion":"17.14.1","productId":"Microsoft.VisualStudio.Product.BuildTools","displayName":"Build Tools 2022","isComplete":false,"isPrerelease":true}
            ]
            """;
        var list = VisualStudioLocator.Parse(json);
        Assert.Equal(2, list.Count);
        Assert.Equal(@"C:\VS\BT", list[0].Path);
        Assert.True(list[0].IsBuildTools);
        Assert.False(list[0].IsComplete);
        Assert.True(list[0].IsPrerelease);
        Assert.Equal("Visual Studio Community 2019", list[1].Name);
        Assert.False(list[1].IsBuildTools);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    public void Parse_GarbageMeansNothingFound(string output) => Assert.Empty(VisualStudioLocator.Parse(output));

    [Fact]
    public async Task Find_PicksNewestMsvc_AmdMsBuild_AndVcVars()
    {
        var m = MachineWithBuildTools();
        var list = await VisualStudioLocator.FindAsync(m.Lookup);
        var vs = Assert.Single(list);
        Assert.Equal("14.44.35207", vs.Msvc!.Version);
        Assert.EndsWith(@"14.44.35207\bin\Hostx64\x64\cl.exe", vs.Msvc.Compiler);
        Assert.EndsWith(@"Bin\amd64\MSBuild.exe", vs.MsBuild);
        Assert.NotNull(vs.VcVarsAll);
        Assert.Contains(m.Started, s => s.File == VsWhere && s.Args.Contains("-products *"));
    }

    [Fact]
    public async Task Find_OnArm64_UsesArmHostFolders()
    {
        var m = MachineWithBuildTools();
        m.Arch = Architecture.Arm64;
        m.AddFile(BuildTools + @"\VC\Tools\MSVC\14.44.35207\bin\Hostarm64\arm64\cl.exe");
        var vs = Assert.Single(await VisualStudioLocator.FindAsync(m.Lookup));
        Assert.EndsWith(@"Hostarm64\arm64\cl.exe", vs.Msvc!.Compiler);
        Assert.EndsWith(@"Bin\MSBuild.exe", vs.MsBuild); // no arm64 MSBuild folder in this install
        Assert.Equal("arm64", VisualStudioLocator.VcVarsArchitecture(Architecture.Arm64));
    }

    [Fact]
    public async Task Find_WithoutCppWorkload_HasNoMsvc()
    {
        var m = new FakeMachine();
        m.AddProgram(VsWhere, _ => new ProcessOutput(0, VsJson((@"C:\VS\Com", "17.14.1", "Microsoft.VisualStudio.Product.Community", true))));
        m.AddFile(@"C:\VS\Com\MSBuild\Current\Bin\amd64\MSBuild.exe");
        var report = await ToolchainScanner.ScanAsync(m.Lookup);
        var vs = Assert.Single(report.VisualStudio);
        Assert.Null(vs.Msvc);
        Assert.Null(report.CppInstance);
        Assert.False(report.CanBuildCpp);
        Assert.NotNull(report.MsBuild);
    }

    [Fact]
    public async Task Scan_WithoutVsWhere_FindsNoVisualStudio()
    {
        var m = new FakeMachine();
        var report = await ToolchainScanner.ScanAsync(m.Lookup);
        Assert.False(report.HasVsWhere);
        Assert.Empty(report.VisualStudio);
        Assert.Null(report.WindowsSdk);
        Assert.Null(report.Dotnet);
        Assert.All(report.Tools, t => Assert.Equal(ToolProblem.NotFound, t.Problem));
    }

    [Fact]
    public async Task Scan_CppNeedsCompleteInstanceAndSdk()
    {
        var m = MachineWithBuildTools();
        var kits = @"C:\PF86\Windows Kits\10";
        m.AddFile(kits + @"\Include\10.0.22621.0\um\Windows.h");
        m.AddFile(kits + @"\Lib\10.0.22621.0\um\x64\kernel32.lib");
        m.AddFile(kits + @"\Include\10.0.26100.0\shared\x.h"); // headers only partly installed
        var report = await ToolchainScanner.ScanAsync(m.Lookup);
        Assert.True(report.CanBuildCpp);
        Assert.Equal(new[] { "10.0.22621.0" }, report.WindowsSdk!.Versions);
    }

    [Fact]
    public void WindowsSdk_RegistryRootWins()
    {
        var m = new FakeMachine { KitsRoot = @"D:\Kits\10\" };
        m.AddFile(@"D:\Kits\10\Include\10.0.26100.0\um\Windows.h");
        m.AddFile(@"D:\Kits\10\Lib\10.0.26100.0\um\x64\kernel32.lib");
        m.AddFile(@"D:\Kits\10\Include\10.0.19041.0\um\Windows.h");
        m.AddFile(@"D:\Kits\10\Lib\10.0.19041.0\um\x64\kernel32.lib");
        var sdk = SdkLocator.FindWindowsSdk(m.Lookup)!;
        Assert.Equal(@"D:\Kits\10\", sdk.Root);
        Assert.Equal(new[] { "10.0.26100.0", "10.0.19041.0" }, sdk.Versions);
    }

    [Fact]
    public void Dotnet_ListsSdkFoldersWithDotnetDll()
    {
        var m = new FakeMachine();
        m.Env["PATH"] = @"C:\PF\dotnet";
        m.AddFile(@"C:\PF\dotnet\dotnet.exe");
        m.AddFile(@"C:\PF\dotnet\sdk\8.0.400\dotnet.dll");
        m.AddFile(@"C:\PF\dotnet\sdk\10.0.404\dotnet.dll");
        m.AddFile(@"C:\PF\dotnet\sdk\NuGetFallbackFolder\x.nupkg");
        var dotnet = SdkLocator.FindDotnet(m.Lookup)!;
        Assert.Equal(@"C:\PF\dotnet\dotnet.exe", dotnet.Dotnet);
        Assert.Equal(new[] { "10.0.404", "8.0.400" }, dotnet.Versions);
    }

    [Fact]
    public async Task Tools_RealPythonBeatsStoreAlias_AndVersionIsParsed()
    {
        var m = new FakeMachine();
        m.Env["PATH"] = @"C:\Users\u\AppData\Local\Microsoft\WindowsApps;C:\Python313";
        m.AddProgram(@"C:\Users\u\AppData\Local\Microsoft\WindowsApps\python.exe", _ => new ProcessOutput(9009, "Python was not found"));
        m.AddProgram(@"C:\Python313\python.exe", _ => new ProcessOutput(0, "Python 3.13.1\r\n"));
        var python = await ExternalTools.FindAsync(ExternalTools.Known.First(t => t.Id == "python"), m.Lookup, Array.Empty<VsInstance>());
        Assert.True(python.IsUsable);
        Assert.Equal(@"C:\Python313\python.exe", python.Path);
        Assert.Equal("3.13.1", python.Version);
    }

    [Fact]
    public async Task Tools_OnlyStoreAlias_IsReportedAsSuch()
    {
        var m = new FakeMachine();
        m.Env["PATH"] = @"C:\Users\u\AppData\Local\Microsoft\WindowsApps";
        m.AddProgram(@"C:\Users\u\AppData\Local\Microsoft\WindowsApps\python.exe", _ => new ProcessOutput(9009, "Python was not found"));
        var python = await ExternalTools.FindAsync(ExternalTools.Known.First(t => t.Id == "python"), m.Lookup, Array.Empty<VsInstance>());
        Assert.False(python.IsUsable);
        Assert.Equal(ToolProblem.StoreAlias, python.Problem);
    }

    [Fact]
    public async Task Tools_CMakeFromVisualStudio_WhenNotOnPath()
    {
        var m = MachineWithBuildTools();
        var cmake = BuildTools + @"\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe";
        m.AddProgram(cmake, _ => new ProcessOutput(0, "cmake version 3.31.6-msvc6\n\nCMake suite maintained…"));
        var report = await ToolchainScanner.ScanAsync(m.Lookup);
        var tool = report.Tool("cmake")!;
        Assert.Equal(cmake, tool.Path);
        Assert.Equal("3.31.6-msvc6", tool.Version);
    }

    [Theory]
    [InlineData("v22.11.0\n", "22.11.0")]
    [InlineData("git version 2.47.1.windows.2", "2.47.1.windows.2")]
    [InlineData("PHP 8.3.14 (cli) (built: Nov 19 2024)", "8.3.14")]
    [InlineData("PowerShell 7.5.0", "7.5.0")]
    [InlineData("clangd version 19.1.5\nFeatures: windows", "19.1.5")]
    [InlineData("no digits", null)]
    public void ParseVersion(string output, string? expected) => Assert.Equal(expected, ExternalTools.ParseVersion(output));

    [Fact]
    public void DevEnvironment_KeepsOnlyChangedVariables()
    {
        var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = @"C:\Windows",
            ["USERNAME"] = "u",
        };
        var output = string.Join("\r\n",
            "**********************************************************************",
            "** Visual Studio 2022 Developer Command Prompt v17.14",
            DevEnvironment.Marker + " ",
            @"=C:=C:\work",
            @"INCLUDE=C:\VC\include;C:\Kits\um",
            @"Path=C:\VC\bin;C:\Windows",
            "USERNAME=u",
            @"VCToolsInstallDir=C:\VC\Tools\MSVC\14.44.35207\",
            "");
        var result = DevEnvironment.Parse(output, before, "vcvarsall.bat", "x64");
        Assert.Null(result.Error);
        var env = result.Environment!.Changed;
        Assert.Equal(3, env.Count);
        Assert.Equal(@"C:\VC\bin;C:\Windows", env["PATH"]);
        Assert.False(env.ContainsKey("USERNAME"));
        Assert.False(env.ContainsKey("=C:"));
    }

    [Fact]
    public void DevEnvironment_ReportsVcVarsError()
    {
        var output = "[ERROR:vcvarsall.bat] Invalid argument found : x65\r\n[ERROR:vcvarsall.bat] Error in script usage.\r\n";
        var result = DevEnvironment.Parse(output, new Dictionary<string, string>(), "vcvarsall.bat", "x65");
        Assert.Null(result.Environment);
        Assert.Contains("Invalid argument", result.Error);
    }

    [Fact]
    public void DevEnvironment_WithoutCompilerVariables_IsAnError()
    {
        var output = $"[ERROR:vcvars] something\r\n{DevEnvironment.Marker}\r\nPATH=C:\\x\r\n";
        var result = DevEnvironment.Parse(output, new Dictionary<string, string>(), "vcvarsall.bat", "x64");
        Assert.Null(result.Environment);
        Assert.Contains("something", result.Error);
    }

    [Fact]
    public async Task DevEnvironment_RunsVcVarsThroughCmdWithQuotes()
    {
        var m = new FakeMachine();
        m.Env["ComSpec"] = @"C:\Windows\System32\cmd.exe";
        m.AddProgram(@"C:\Windows\System32\cmd.exe", _ => new ProcessOutput(0, $"{DevEnvironment.Marker}\r\nINCLUDE=a\r\nVCToolsInstallDir=b\r\n"));
        var result = await DevEnvironment.CaptureAsync(m.Lookup, @"C:\Program Files\VS\vcvarsall.bat", "x64");
        Assert.NotNull(result.Environment);
        var args = m.Started.Single().Args;
        Assert.StartsWith("/d /s /c \"\"C:\\Program Files\\VS\\vcvarsall.bat\" x64 && echo ", args);
        Assert.EndsWith("&& set\"", args);
    }

    [Fact]
    public async Task System_FindsDotnetAndRunsVsWhereOnThisMachine()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var report = await ToolchainScanner.ScanAsync(ToolchainLookup.System);
        Assert.NotNull(report.Dotnet); // the tests themselves run on a .NET SDK
        Assert.NotEmpty(report.Dotnet!.Versions);
    }
}
