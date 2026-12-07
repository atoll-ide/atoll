using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Atoll.Core.Localization;

namespace Atoll.Core.Terminal;

/// <summary>A shell the integrated terminal can start.</summary>
public sealed record ShellProfile(string Id, string Name, string Path, IReadOnlyList<string> Arguments, ShellKind Kind)
{
    /// <summary>Profiles of programs plugins run in a tab (not shells): their ids start with this.</summary>
    public const string ProgramPrefix = "program:";

    /// <summary>Whether the IDE can mark the prompt in this shell (needed for completion).</summary>
    public bool SupportsIntegration => Id != "wsl" && !IsProgram;

    /// <summary>A program run in a tab (see <see cref="ProgramPrefix"/>): no prompt, no shell integration.</summary>
    public bool IsProgram => Id.StartsWith(ProgramPrefix, System.StringComparison.Ordinal);
}

/// <summary>What <see cref="ShellDetector"/> needs from the system; replaceable in tests.</summary>
public sealed record ShellLookup(Func<string, bool> FileExists, Func<string, string?> GetEnvironment, bool IsWindows)
{
    public static ShellLookup System { get; } = new(File.Exists, Environment.GetEnvironmentVariable, OperatingSystem.IsWindows());
}

/// <summary>Finds the installed shells: PowerShell 7, Windows PowerShell, cmd, Git Bash, WSL.</summary>
public static class ShellDetector
{
    public static IReadOnlyList<ShellProfile> Detect() => Detect(ShellLookup.System);

    public static IReadOnlyList<ShellProfile> Detect(ShellLookup lookup)
    {
        return lookup.IsWindows ? DetectWindows(lookup) : DetectUnix(lookup);
    }

    /// <summary>The saved shell if it is still installed, otherwise the first one found.</summary>
    public static ShellProfile? PickDefault(IReadOnlyList<ShellProfile> shells, string? savedId) =>
        shells.FirstOrDefault(s => s.Id == savedId) ?? shells.FirstOrDefault();

    private static List<ShellProfile> DetectWindows(ShellLookup lookup)
    {
        var result = new List<ShellProfile>();
        var systemRoot = lookup.GetEnvironment("SystemRoot") ?? @"C:\Windows";
        var system32 = System.IO.Path.Combine(systemRoot, "System32");
        var programFiles = lookup.GetEnvironment("ProgramFiles") ?? @"C:\Program Files";

        var pwsh = FindInPath(lookup, "pwsh.exe")
                   ?? Existing(lookup, System.IO.Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe"));
        if (pwsh is not null)
        {
            result.Add(new ShellProfile("pwsh", "PowerShell 7", pwsh, new[] { "-NoLogo" }, ShellKind.PowerShell));
        }

        var powershell = Existing(lookup, System.IO.Path.Combine(system32, "WindowsPowerShell", "v1.0", "powershell.exe"));
        if (powershell is not null)
        {
            result.Add(new ShellProfile("powershell", "Windows PowerShell", powershell, new[] { "-NoLogo" }, ShellKind.PowerShell));
        }

        var cmd = Existing(lookup, lookup.GetEnvironment("ComSpec") ?? "")
                  ?? Existing(lookup, System.IO.Path.Combine(system32, "cmd.exe"));
        if (cmd is not null)
        {
            result.Add(new ShellProfile("cmd", L.T("terminal.cmd", "Command Prompt"), cmd, Array.Empty<string>(), ShellKind.Cmd));
        }

        var gitBash = FindGitBash(lookup, programFiles);
        if (gitBash is not null)
        {
            result.Add(new ShellProfile("gitbash", "Git Bash", gitBash, new[] { "--login", "-i" }, ShellKind.Posix));
        }

        var wsl = Existing(lookup, System.IO.Path.Combine(system32, "wsl.exe"));
        if (wsl is not null)
        {
            result.Add(new ShellProfile("wsl", "WSL", wsl, Array.Empty<string>(), ShellKind.Posix));
        }

        return result;
    }

    /// <summary>
    /// Git Bash lives in Git's "bin" folder. Not System32\bash.exe: that one is WSL.
    /// Also derived from git.exe on PATH, which is usually Git\cmd\git.exe.
    /// </summary>
    private static string? FindGitBash(ShellLookup lookup, string programFiles)
    {
        var candidates = new List<string>
        {
            System.IO.Path.Combine(programFiles, "Git", "bin", "bash.exe"),
        };

        if (lookup.GetEnvironment("ProgramFiles(x86)") is { } x86)
        {
            candidates.Add(System.IO.Path.Combine(x86, "Git", "bin", "bash.exe"));
        }

        if (lookup.GetEnvironment("LOCALAPPDATA") is { } local)
        {
            candidates.Add(System.IO.Path.Combine(local, "Programs", "Git", "bin", "bash.exe"));
        }

        if (FindInPath(lookup, "git.exe") is { } git
            && System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(git)) is { } gitRoot)
        {
            candidates.Add(System.IO.Path.Combine(gitRoot, "bin", "bash.exe"));
        }

        return candidates.FirstOrDefault(lookup.FileExists);
    }

    private static List<ShellProfile> DetectUnix(ShellLookup lookup)
    {
        var result = new List<ShellProfile>();
        var login = lookup.GetEnvironment("SHELL");
        if (!string.IsNullOrEmpty(login) && lookup.FileExists(login))
        {
            result.Add(new ShellProfile(System.IO.Path.GetFileName(login), System.IO.Path.GetFileName(login), login, new[] { "-l" }, ShellKind.Posix));
        }

        foreach (var path in new[] { "/bin/bash", "/bin/zsh", "/bin/sh" })
        {
            if (path != login && lookup.FileExists(path))
            {
                var name = System.IO.Path.GetFileName(path);
                result.Add(new ShellProfile(name, name, path, new[] { "-l" }, ShellKind.Posix));
            }
        }

        return result;
    }

    private static string? FindInPath(ShellLookup lookup, string fileName)
    {
        var path = lookup.GetEnvironment("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var separator = lookup.IsWindows ? ';' : ':';
        foreach (var dir in path.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = System.IO.Path.Combine(dir.Trim('"'), fileName);
            if (lookup.FileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? Existing(ShellLookup lookup, string path) =>
        path.Length > 0 && lookup.FileExists(path) ? path : null;
}
