using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Atoll.Core.Languages;

namespace Atoll.Core.Toolchain;

/// <summary>
/// A program a language plugin needs (PHP, Python, CMake…), from "contributes.tools" in its plugin.json:
/// how to find a copy already on the machine and, when there is none, which portable archive the IDE
/// downloads (checked by SHA-256) into %APPDATA%\Atoll\tools\&lt;id&gt;@&lt;version&gt;. The IDE's copies are put
/// at the front of PATH of the IDE's own process, so only the IDE's terminals, servers and runs see them.
/// In <see cref="Env"/>, <c>${toolDir}</c> is the folder the tool is unpacked into.
/// </summary>
public sealed class ToolDefinition
{
    /// <summary>E.g. "php"; letters, digits, "-", "_" and "." only (it names a folder).</summary>
    public string Id { get; set; } = "";

    /// <summary>Readable name, e.g. "PHP".</summary>
    public string Name { get; set; } = "";

    /// <summary>What the program is for, in a sentence or two: shown on the Tools page.</summary>
    public string? Description { get; set; }

    /// <summary>The version the archives are, e.g. "8.4.14".</summary>
    public string Version { get; set; } = "";

    /// <summary>Platform ("win-x64", "win-arm64"…) → archive (.zip, .tar.gz or a bare program).</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)] // keeps the case-insensitive dictionary
    public Dictionary<string, ArchiveDownload> Downloads { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Instead of fixed <see cref="Downloads"/>: the newest release of a channel, looked up when installing
    /// (.NET publishes a patch every month). <see cref="Version"/> is then the channel's name ("10.0").
    /// </summary>
    public ToolReleases? Releases { get; set; }

    /// <summary>The main program inside the unpacked folder, e.g. "php.exe" or "bin/cmake.exe".</summary>
    public string Executable { get; set; } = "";

    /// <summary>Folders inside the unpacked folder that go to PATH; empty: the folder of <see cref="Executable"/>.</summary>
    public List<string> Path { get; set; } = new();

    /// <summary>Environment variables the IDE's processes get while the tool is installed, e.g. "DOTNET_ROOT": "${toolDir}".</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)] // keeps the case-insensitive dictionary
    public Dictionary<string, string> Env { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Arguments that print the version.</summary>
    public string VersionArgs { get; set; } = "--version";

    /// <summary>The oldest version found on the machine that is good enough; null: any version.</summary>
    public string? MinVersion { get; set; }

    /// <summary>Program names to look for on the machine; empty: the file name of <see cref="Executable"/>.</summary>
    public List<string> SystemNames { get; set; } = new();

    /// <summary>Paths inside the archive that are not unpacked (see <see cref="ArchiveServer.Exclude"/>).</summary>
    public List<string> Exclude { get; set; } = new();

    /// <summary>
    /// Files written after unpacking, when they are not there yet (a user's changes are kept), e.g. a
    /// php.ini that points to the tool's own extensions. <c>${toolDir}</c> is filled in.
    /// </summary>
    public List<ToolFile> Files { get; set; } = new();

    /// <summary>
    /// Small start scripts in the tool's folder: "composer" → php composer.phar. Each becomes
    /// &lt;name&gt;.cmd (cmd, PowerShell) and &lt;name&gt; (Git Bash).
    /// </summary>
    public List<ToolLauncher> Launchers { get; set; } = new();

    /// <summary>
    /// Arguments the program is run with before its folder is deleted, to stop what it left running and
    /// holding its files (dotnet: "build-server shutdown").
    /// </summary>
    public List<string> BeforeRemove { get; set; } = new();

    /// <summary>
    /// More archives unpacked into subfolders after the main one, each checked by its own SHA-256: a program
    /// and what only works together with it (PHP_CodeSniffer and the WordPress standards), installed and
    /// removed as one tool, with one question to the user.
    /// </summary>
    public List<ToolPart> Parts { get; set; } = new();

    /// <summary>Ids of tools this one needs to run (Composer needs PHP); they are installed first.</summary>
    public List<string> Requires { get; set; } = new();

    /// <summary>Where the license is, shown before installing.</summary>
    public string? License { get; set; }

    /// <summary>What the user is told before installing (a runtime it needs, a license condition), or null.</summary>
    public string? Notice { get; set; }

    /// <summary>The plugin that declared it (set by <see cref="LanguageRegistry"/>).</summary>
    [JsonIgnore]
    public string PluginId { get; set; } = "";

    /// <summary>"php@8.4.14": the store folder and what the user is shown.</summary>
    [JsonIgnore]
    public string Key => $"{Id}@{Version}";

    public bool IsValid => IsSafeName(Id) && IsSafeName(Version) && IsRelative(Executable) && Path.All(IsRelative)
                           && (Downloads.Count > 0 || Releases is { IsValid: true })
                           && Files.All(f => IsRelative(f.Path)) && Parts.All(p => p.IsValid) && Launchers.All(l => IsSafeName(l.Name) && l.Command.Length > 0);

    /// <summary>The archive for this machine, or null when the tool is not published for it (or is looked up when installing).</summary>
    public ArchiveDownload? ForThisMachine() =>
        ArchiveServer.PlatformKey() is { } key && Downloads.TryGetValue(key, out var download) && download.Url.Length > 0 && download.Sha256.Length > 0
            ? download
            : null;

    /// <summary>The IDE can download it for this machine: a fixed archive, or a release channel for a Windows machine.</summary>
    [JsonIgnore]
    public bool CanDownload => ForThisMachine() is not null
                               || (Releases is { IsValid: true } && ArchiveServer.PlatformKey() is { } key && key.StartsWith("win-", StringComparison.Ordinal));

    /// <summary>Bytes to download as far as known before installing (a channel's size is the plugin's estimate); 0 when unknown.</summary>
    [JsonIgnore]
    public long ApproxSize => (ForThisMachine()?.Size ?? Releases?.Size ?? 0) + Parts.Sum(p => p.Size);

    /// <summary>A copy of this description for one found release: its version and the file for this machine.</summary>
    public ToolDefinition WithRelease(string version, ArchiveDownload download) => new()
    {
        Id = Id, Name = Name,
        Description = Description, Version = version, Executable = Executable, Path = Path.ToList(),
        Env = new Dictionary<string, string>(Env, StringComparer.OrdinalIgnoreCase), VersionArgs = VersionArgs, MinVersion = MinVersion,
        SystemNames = SystemNames.ToList(), Exclude = Exclude.ToList(), Files = Files.ToList(), Parts = Parts.ToList(), Launchers = Launchers.ToList(),
        Requires = Requires.ToList(), BeforeRemove = BeforeRemove.ToList(), License = License, Notice = Notice, PluginId = PluginId,
        Downloads = { [ArchiveServer.PlatformKey() ?? "win-x64"] = download },
    };

    /// <summary>How to look for the tool on the machine (PATH and the copies inside Visual Studio).</summary>
    public ToolSpec ToSpec() =>
        new(Id, Name.Length > 0 ? Name : Id,
            SystemNames.Count > 0 ? SystemNames : new List<string> { System.IO.Path.GetFileName(Executable.Replace('/', '\\')) },
            VersionArgs, "");

    /// <summary>A folder name part: no separators, no "..", nothing Windows refuses.</summary>
    public static bool IsSafeName(string name) =>
        name.Length is > 0 and <= 64 && name != "." && name != ".." && !name.EndsWith('.')
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '+');

    /// <summary>A path that stays inside the tool's folder: relative, without "..".</summary>
    public static bool IsRelative(string path) =>
        path.Length > 0 && !System.IO.Path.IsPathRooted(path) && !path.Contains(':')
        && path.Replace('\\', '/').Split('/').All(part => part != "..");

    /// <summary>The text of <c>&lt;name&gt;.cmd</c>: runs the command with the arguments and whatever the user adds.</summary>
    public static string CmdLauncher(ToolLauncher launcher, string toolDir)
    {
        var args = launcher.Args.Select(a => Quote(Expand(a, toolDir).Replace('/', '\\')));
        return "@echo off\r\n" + string.Join(" ", new[] { Quote(Expand(launcher.Command, toolDir).Replace('/', '\\')) }.Concat(args)) + " %*\r\n";

        static string Quote(string s) => "\"" + s.Replace("\"", "") + "\"";
    }

    /// <summary>The text of the extensionless script for Git Bash (forward slashes, single quotes).</summary>
    public static string ShLauncher(ToolLauncher launcher, string toolDir)
    {
        var args = launcher.Args.Select(a => Quote(Expand(a, toolDir).Replace('\\', '/')));
        return "#!/bin/sh\nexec " + string.Join(" ", new[] { Quote(Expand(launcher.Command, toolDir).Replace('\\', '/')) }.Concat(args)) + " \"$@\"\n";

        static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";
    }

    /// <summary><c>${toolDir}</c> → the tool's folder.</summary>
    public static string Expand(string text, string toolDir) => text.Replace("${toolDir}", toolDir, StringComparison.Ordinal);
}

/// <summary>Where the newest release of a tool is looked up (see <see cref="ToolDefinition.Releases"/>).</summary>
public sealed class ToolReleases
{
    /// <summary>
    /// "dotnet-sdk": .NET's release metadata (builds.dotnet.microsoft.com), checked by its SHA-512;
    /// "python": python.org's index for the Python install manager, checked by its SHA-256.
    /// </summary>
    public string Kind { get; set; } = "";

    /// <summary>The channel, e.g. "10.0".</summary>
    public string Channel { get; set; } = "";

    /// <summary>About how big the download is, for the question before installing; 0 when unknown.</summary>
    public long Size { get; set; }

    public bool IsValid => Kind is "dotnet-sdk" or "python" && System.Text.RegularExpressions.Regex.IsMatch(Channel, @"^\d{1,3}\.\d{1,3}$");

    /// <summary>Where the releases are looked up, for the question before installing.</summary>
    [JsonIgnore]
    public string Host => Kind == "python" ? "www.python.org" : "builds.dotnet.microsoft.com";

    /// <summary>The checksum the source publishes.</summary>
    [JsonIgnore]
    public string HashName => Kind == "python" ? "SHA-256" : "SHA-512";
}

/// <summary>One more archive of a tool, unpacked into <see cref="Path"/> inside its folder (see <see cref="ToolDefinition.Parts"/>).</summary>
public sealed class ToolPart
{
    /// <summary>The subfolder, e.g. "standards/wpcs" (relative, without "..").</summary>
    public string Path { get; set; } = "";

    public string Url { get; set; } = "";

    public string Sha256 { get; set; } = "";

    /// <summary>Size in bytes, for the question to the user; 0 when unknown.</summary>
    public long Size { get; set; }

    public bool IsValid => ToolDefinition.IsRelative(Path) && Url.StartsWith("https://", System.StringComparison.OrdinalIgnoreCase) && Sha256.Length == 64;
}

/// <summary>A file a tool needs that its archive does not have (see <see cref="ToolDefinition.Files"/>).</summary>
public sealed class ToolFile
{
    public string Path { get; set; } = "";

    public List<string> Lines { get; set; } = new();
}

/// <summary>A start script (see <see cref="ToolDefinition.Launchers"/>).</summary>
public sealed class ToolLauncher
{
    /// <summary>The command the user types, e.g. "composer".</summary>
    public string Name { get; set; } = "";

    /// <summary>The program it runs: a name found on PATH ("php") or a path with ${toolDir}.</summary>
    public string Command { get; set; } = "";

    public List<string> Args { get; set; } = new();
}
