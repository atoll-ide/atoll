using System.Collections.Generic;
using System.IO;
using System.Linq;
using Atoll.Core.Terminal;
using Xunit;

namespace Atoll.Core.Tests;

public class ShellDetectorTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "fake-system");
    private static readonly string Windows = Path.Combine(Root, "Windows");
    private static readonly string System32 = Path.Combine(Windows, "System32");
    private static readonly string ProgramFiles = Path.Combine(Root, "Program Files");

    private static ShellLookup Lookup(IEnumerable<string> files, Dictionary<string, string>? env = null)
    {
        var set = new HashSet<string>(files);
        var vars = new Dictionary<string, string>
        {
            ["SystemRoot"] = Windows,
            ["ProgramFiles"] = ProgramFiles,
        };
        foreach (var (key, value) in env ?? new())
        {
            vars[key] = value;
        }

        return new ShellLookup(set.Contains, name => vars.TryGetValue(name, out var v) ? v : null, IsWindows: true);
    }

    [Fact]
    public void FindsAllWindowsShells_InOrder()
    {
        var files = new[]
        {
            Path.Combine(ProgramFiles, "PowerShell", "7", "pwsh.exe"),
            Path.Combine(System32, "WindowsPowerShell", "v1.0", "powershell.exe"),
            Path.Combine(System32, "cmd.exe"),
            Path.Combine(ProgramFiles, "Git", "bin", "bash.exe"),
            Path.Combine(System32, "wsl.exe"),
            Path.Combine(System32, "bash.exe"), // WSL's bash, must not be taken for Git Bash
        };

        var shells = ShellDetector.Detect(Lookup(files));

        Assert.Equal(new[] { "pwsh", "powershell", "cmd", "gitbash", "wsl" }, shells.Select(s => s.Id));
        Assert.Equal(Path.Combine(ProgramFiles, "Git", "bin", "bash.exe"), shells[3].Path);
        Assert.Equal(new[] { "--login", "-i" }, shells[3].Arguments);
    }

    [Fact]
    public void MissingShells_AreSkipped()
    {
        var shells = ShellDetector.Detect(Lookup(new[] { Path.Combine(System32, "cmd.exe") }));

        Assert.Equal("cmd", Assert.Single(shells).Id);
    }

    [Fact]
    public void PwshAndGitBash_FoundThroughPath()
    {
        var tools = Path.Combine(Root, "tools");
        var gitRoot = Path.Combine(Root, "MyGit");
        var files = new[]
        {
            Path.Combine(tools, "pwsh.exe"),
            Path.Combine(gitRoot, "cmd", "git.exe"),
            Path.Combine(gitRoot, "bin", "bash.exe"),
        };
        var env = new Dictionary<string, string>
        {
            ["PATH"] = $"{Path.Combine(Root, "empty")};\"{tools}\";{Path.Combine(gitRoot, "cmd")}",
        };

        var shells = ShellDetector.Detect(Lookup(files, env));

        Assert.Equal(Path.Combine(tools, "pwsh.exe"), shells.Single(s => s.Id == "pwsh").Path);
        Assert.Equal(Path.Combine(gitRoot, "bin", "bash.exe"), shells.Single(s => s.Id == "gitbash").Path);
    }

    [Fact]
    public void PickDefault_PrefersSavedShell_FallsBackToFirst()
    {
        var shells = new[]
        {
            new ShellProfile("pwsh", "PowerShell 7", "pwsh.exe", new string[0], ShellKind.PowerShell),
            new ShellProfile("cmd", "cmd", "cmd.exe", new string[0], ShellKind.Cmd),
        };

        Assert.Equal("cmd", ShellDetector.PickDefault(shells, "cmd")?.Id);
        Assert.Equal("pwsh", ShellDetector.PickDefault(shells, "gitbash")?.Id); // uninstalled since
        Assert.Equal("pwsh", ShellDetector.PickDefault(shells, null)?.Id);
        Assert.Null(ShellDetector.PickDefault(new ShellProfile[0], "cmd"));
    }

    [Fact]
    public void RealSystem_DoesNotThrow()
    {
        var shells = ShellDetector.Detect();
        Assert.All(shells, s => Assert.True(File.Exists(s.Path)));
    }
}
