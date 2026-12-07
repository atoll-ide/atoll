using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Atoll.Core.Languages;
using Atoll.Core.Running;
using Xunit;

namespace Atoll.Core.Tests;

/// <summary>Placeholders, runners from plugins, .ide/run.json, the steps and the cmd script that runs them.</summary>
public sealed class RunPlannerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"atoll-run-{Guid.NewGuid():N}");

    public RunPlannerTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly RunContext Context = new(@"C:\proj\src\app.py", @"C:\proj", name => name == "HOME_X" ? @"C:\home" : null);

    [Theory]
    [InlineData("${file}", @"C:\proj\src\app.py")]
    [InlineData("${fileDirname}", @"C:\proj\src")]
    [InlineData("${fileBasename}", "app.py")]
    [InlineData("${fileBasenameNoExtension}.exe", "app.exe")]
    [InlineData("${fileExtname}", ".py")]
    [InlineData("${workspaceFolder}/build", @"C:\proj/build")]
    [InlineData("${relativeFile}", @"src\app.py")]
    [InlineData("${env:HOME_X} ${env:MISSING}!", @"C:\home !")]
    [InlineData("no placeholders", "no placeholders")]
    public void Variables(string text, string expected) => Assert.Equal(expected, RunVariables.Expand(text, Context));

    [Theory]
    [InlineData("${nope}", "unknown")]
    [InlineData("${file", "unclosed")]
    public void Variables_Errors(string text, string message) =>
        Assert.Contains(message, Assert.Throws<RunException>(() => RunVariables.Expand(text, Context)).Message);

    [Fact]
    public void Variables_FileNeeded_WithoutFile()
    {
        var context = new RunContext(null, @"C:\proj");
        Assert.Contains("no file", Assert.Throws<RunException>(() => RunVariables.Expand("${file}", context)).Message);
        Assert.Contains("no project folder is open", Assert.Throws<RunException>(() => RunVariables.Expand("${workspaceFolder}", new RunContext(null, null))).Message);
    }

    [Fact]
    public void Runners_FromPluginJson_FirstPluginWins()
    {
        const string json = """
            {
              "runners": [
                { "language": "python", "name": "Python", "command": "python", "args": [ "${file}" ] },
                { "language": "c", "command": "${fileDirname}/${fileBasenameNoExtension}.exe",
                  "build": { "command": "clang", "args": [ "${file}", "-o", "${fileBasenameNoExtension}.exe" ] } },
                { "language": "", "command": "x" }
              ]
            }
            """;
        var first = JsonSerializer.Deserialize<PluginContributions>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var second = new PluginContributions { Runners = { new RunnerContribution { Language = "python", Command = "py" } } };
        var registry = new LanguageRegistry(new[] { new LanguagePack("a", _dir, first), new LanguagePack("b", _dir, second) });

        Assert.Equal(2, registry.Runners.Count); // the one without a language is refused
        Assert.Equal("python", registry.Runners.Single(r => r.Language == "python").Command);
        Assert.Equal("a", registry.Runners[0].PluginId);
    }

    [Fact]
    public void ForFile_RunsInTheFilesFolder()
    {
        var runners = new[] { new RunnerContribution { Language = "python", Command = "python", Args = { "${file}" } } };
        var plan = RunPlanner.ForFile(@"C:\proj\src\app.py", "python", runners, new RunContext(null, @"C:\proj"))!;

        var step = Assert.Single(plan.Steps);
        Assert.Equal("python", step.Program);
        Assert.Equal(new[] { @"C:\proj\src\app.py" }, step.Arguments);
        Assert.Equal(@"C:\proj\src", step.WorkingDirectory);
        Assert.Equal("app.py", plan.Name);
        Assert.Null(RunPlanner.ForFile(@"C:\proj\a.rs", "rust", runners, Context));
    }

    [Fact]
    public void ForFile_BuildFirst()
    {
        var runner = new RunnerContribution
        {
            Language = "c", Command = "${fileDirname}/${fileBasenameNoExtension}.exe",
            Build = new RunCommand { Command = "clang", Args = { "${file}", "-o", "${fileBasenameNoExtension}.exe" } },
        };
        var plan = RunPlanner.ForFile(@"C:\p\hello.c", "c", new[] { runner }, new RunContext(null, null))!;

        Assert.Equal(new[] { "Build", "hello.c" }, plan.Steps.Select(s => s.Title));
        Assert.Equal(new[] { @"C:\p\hello.c", "-o", "hello.exe" }, plan.Steps[0].Arguments);
        Assert.Equal(@"C:\p/hello.exe", plan.Steps[1].Program);
    }

    private static RunnerContribution CppRunner() => new()
    {
        Language = "cpp", Command = @"${fileDirname}\${fileBasenameNoExtension}.exe",
        Compilers =
        {
            ["llvm-mingw"] = new RunCommand { Command = "clang++", Args = { "${file}", "-o", @"${fileDirname}\${fileBasenameNoExtension}.exe" } },
            ["msvc"] = new RunCommand { Command = "cl", Args = { "/nologo", "${file}", @"/Fe:${fileDirname}\${fileBasenameNoExtension}.exe" } },
        },
    };

    [Fact]
    public void ForFile_BuildStepByCompiler()
    {
        var runners = new[] { CppRunner() };
        var context = new RunContext(null, null);

        var free = RunPlanner.ForFile(@"C:\p\main.cpp", "cpp", runners, context, "llvm-mingw")!;
        Assert.Equal("clang++", free.Steps[0].Program);
        Assert.Equal(@"C:\p\main.exe", free.Steps[1].Program);

        var msvc = RunPlanner.ForFile(@"C:\p\main.cpp", "cpp", runners, context, "msvc")!;
        Assert.Equal("cl", msvc.Steps[0].Program);
        Assert.Contains(@"/Fe:C:\p\main.exe", msvc.Steps[0].Arguments);

        Assert.Contains("no C/C++ compiler", Assert.Throws<RunException>(() => RunPlanner.ForFile(@"C:\p\main.cpp", "cpp", runners, context)).Message);
        Assert.Contains("gcc-13", Assert.Throws<RunException>(() => RunPlanner.ForFile(@"C:\p\main.cpp", "cpp", runners, context, "gcc-13")).Message);
        Assert.True(RunPlanner.RunnerFor("CPP", runners)!.NeedsCompiler);
    }

    [Fact]
    public void Script_SetupIsCalledFirst_Quietly()
    {
        var plan = new RunPlan("main.cpp", new[] { new RunStep("Build", "cl", new[] { "/nologo" }, @"C:\p") }, new Dictionary<string, string>())
        {
            Setup = new RunSetup(@"C:\Program Files\VS\VC\Auxiliary\Build\vcvarsall.bat", new[] { "x64" }, "MSVC (vcvarsall)"),
        };
        var lines = RunScript.Compose(plan).Replace("\r", "").Split('\n');

        Assert.Equal("call \"C:\\Program Files\\VS\\VC\\Auxiliary\\Build\\vcvarsall.bat\" x64 >nul", lines[2]);
        Assert.StartsWith("if errorlevel 1 (echo MSVC ^(vcvarsall^): ", lines[3]);
        Assert.True(Array.IndexOf(lines, "cl /nologo") > 3); // the compiler runs after the environment is set up
    }

    private void WriteRunJson(string text)
    {
        Directory.CreateDirectory(Path.Combine(_dir, ".ide"));
        File.WriteAllText(RunPlanner.RunFilePath(_dir), text);
    }

    [Fact]
    public void Configurations_WithBeforeChain_AndEnvironment()
    {
        WriteRunJson("""
            {
              // comments and trailing commas are fine
              "configurations": [
                { "name": "Build", "command": "cmake", "args": [ "--build", "build" ], "env": { "CC": "clang" } },
                { "name": "Run", "command": "${workspaceFolder}/build/app.exe", "args": [ "--verbose" ], "cwd": "build",
                  "env": { "APP_HOME": "${workspaceFolder}" }, "before": "build" },
                { "name": "", "command": "ignored" },
              ],
            }
            """);
        var file = RunPlanner.Load(_dir);
        Assert.Equal(2, file.Configurations.Count);

        var plan = RunPlanner.ForConfiguration(file, "Run", new RunContext(null, _dir));
        Assert.Equal("Run", plan.Name);
        Assert.Equal(new[] { "Build", "Run" }, plan.Steps.Select(s => s.Title));
        Assert.Equal(_dir, plan.Steps[0].WorkingDirectory); // default: the project folder
        Assert.Equal(Path.Combine(_dir, "build"), plan.Steps[1].WorkingDirectory); // relative cwd: from the project
        Assert.Equal("clang", plan.Environment["CC"]);
        Assert.Equal(_dir, plan.Environment["APP_HOME"]);
    }

    [Fact]
    public void Configurations_Errors()
    {
        Assert.Empty(RunPlanner.Load(_dir).Configurations); // no file: nothing to show

        WriteRunJson("""{ "configurations": [ { "name": "A", "command": "a", "before": "B" }, { "name": "B", "command": "b", "before": "A" } ] }""");
        var loop = RunPlanner.Load(_dir);
        Assert.Contains("circle", Assert.Throws<RunException>(() => RunPlanner.ForConfiguration(loop, "A", new RunContext(null, _dir))).Message);
        Assert.Contains("has no configuration “C”", Assert.Throws<RunException>(() => RunPlanner.ForConfiguration(loop, "C", new RunContext(null, _dir))).Message);

        WriteRunJson("{ \"configurations\": [ { \"name\": \"A\" \"command\": \"a\" } ] }");
        Assert.Contains("run.json", Assert.Throws<RunException>(() => RunPlanner.Load(_dir)).Message);
    }

    [Fact]
    public void Template_IsValidRunJson()
    {
        WriteRunJson(RunPlanner.Template(@"C:\p\main.py"));
        var configuration = Assert.Single(RunPlanner.Load(_dir).Configurations);
        Assert.Equal("Run main.py", configuration.Name);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("/c", "/c")] // cmd does not read a switch in quotes
    [InlineData(@"C:\tools\x.exe", @"C:\tools\x.exe")]
    [InlineData("", "\"\"")]
    [InlineData(@"C:\Program Files\x", "\"C:\\Program Files\\x\"")]
    [InlineData(@"C:\my dir\", "\"C:\\my dir\\\\\"")] // a trailing backslash must not escape the closing quote
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData("100%", "\"100%%\"")]
    [InlineData("a & b | c > d", "\"a & b | c > d\"")]
    public void Script_Quote(string word, string expected) => Assert.Equal(expected, RunScript.Quote(word));

    [Fact]
    public void Script_BatchProgramsAreCalled()
    {
        var plan = new RunPlan("x", new[] { new RunStep("npm", "npm", new[] { "run", "50%" }, @"C:\p"), new RunStep("exe", "node", new[] { "50%" }, @"C:\p") },
            new Dictionary<string, string>());
        var script = RunScript.Compose(plan, isBatch: program => program == "npm"); // "npm" is npm.cmd on PATH

        Assert.Contains("call npm run \"50%%%%\"", script);
        Assert.Contains("\nnode \"50%%\"", script.Replace("\r", ""));
        Assert.True(RunScript.IsBatchFile(@"C:\tools\composer.CMD"));
        Assert.False(RunScript.IsBatchFile("python.exe"));
    }

    /// <summary>The real cmd.exe runs a script: arguments arrive as written, a failing step stops the rest.</summary>
    [Fact]
    public void Script_RunsInCmd_StepsStopOnFailure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // A folder with a space; batch programs that print their arguments as received (%1 keeps the quotes).
        var folder = Path.Combine(_dir, "my folder");
        Directory.CreateDirectory(folder);
        var echo = Path.Combine(folder, "echoargs.cmd");
        File.WriteAllText(echo, "@echo [%1] [%2] [%APP_PCT%]\r\n");
        var fail = Path.Combine(folder, "fail.cmd");
        File.WriteAllText(fail, "@exit /b 3\r\n");
        var plan = new RunPlan("test", new[]
        {
            new RunStep("batch", echo, new[] { "a & b", "50%" }, folder),
            new RunStep("cmd /c", "cmd.exe", new[] { "/c", "echo built & echo twice" }, folder),
            new RunStep("exe", Path.Combine(Environment.SystemDirectory, "where.exe"), new[] { "cmd.exe" }, _dir),
            new RunStep("fails", fail, Array.Empty<string>(), _dir),
            new RunStep("never", echo, new[] { "never" }, _dir),
        }, new Dictionary<string, string> { ["APP_PCT"] = "100%" });
        var path = Path.Combine(_dir, "run.cmd");
        File.WriteAllText(path, RunScript.Compose(plan), new UTF8Encoding(false));

        var info = new ProcessStartInfo("cmd.exe", $"/d /c \"{path}\"") { RedirectStandardOutput = true, UseShellExecute = false };
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.Contains("[\"a & b\"] [\"50%\"] [100%]", output); // after "call": % and & arrive intact
        Assert.Contains("built", output); // cmd /c "<command>" as people write it in run.json
        Assert.Contains("twice", output);
        Assert.Contains("cmd.exe", output, StringComparison.OrdinalIgnoreCase); // the .exe ran and the script went on
        Assert.DoesNotContain("never", output); // the failing step stopped the rest
        Assert.Equal(3, process.ExitCode);
    }
}
