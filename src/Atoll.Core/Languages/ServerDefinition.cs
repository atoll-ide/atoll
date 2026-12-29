using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Atoll.Core.Languages;

/// <summary>A language server from npm, run with the IDE's own Node.js.</summary>
public sealed class NpmServer
{
    [PluginApi]
    public NpmServer()
    {
    }

    /// <summary>Packages for "npm install", e.g. ["typescript-language-server", "typescript@6"].</summary>
    [PluginApi]
    public List<string> Packages { get; set; } = new();

    /// <summary>The package whose "bin" script is the server.</summary>
    [PluginApi]
    public string BinPackage { get; set; } = "";

    /// <summary>Name of the bin entry when the package has several; default: the one named like the package, else the first.</summary>
    public string? Bin { get; set; }

    [PluginApi]
    public List<string> Args { get; set; } = new();

    /// <summary>
    /// Install without optional dependencies ("npm install --omit=optional"): for a package that bundles a
    /// big program as an optional dependency the user may already have (an agent adapter and its agent).
    /// </summary>
    [PluginApi]
    public bool OmitOptional { get; set; }

    /// <summary>
    /// Let npm run the packages' install scripts. Off: a script runs with the user's rights at install time,
    /// and none of our servers needs one (checked 29.11.2026: the only ones in their trees are fsevents —
    /// macOS only — and banners of protobufjs and core-js). See docs/SECURITY.md, S6.
    /// </summary>
    public bool AllowInstallScripts { get; set; }

    /// <summary>
    /// The package-lock.json the plugin ships for these packages, relative to the plugin's folder: with it the
    /// whole tree is installed with "npm ci" exactly as locked (docs/SECURITY.md, S6). Made by tools/lock_servers.py.
    /// </summary>
    public string? Lock { get; set; }

    /// <summary>
    /// A script of the plugin that is the server, relative to the plugin's folder, run instead of the package's own
    /// program: for a tool that has no language server (Prettier) or whose copy in the project comes first (Biome).
    /// <c>${serverDir}</c> in <see cref="Args"/> tells it where the installed packages are.
    /// </summary>
    public string? Script { get; set; }

    /// <summary>The full path of <see cref="Script"/>, set by <see cref="LanguageRegistry"/>.</summary>
    [JsonIgnore]
    public string? ScriptPath { get; set; }

    /// <summary>The full path of <see cref="Lock"/>, set by whoever knows the plugin's folder; null: no lock.</summary>
    [JsonIgnore]
    [PluginApi]
    public string? LockPath { get; set; }

    private string? _lockHash;

    /// <summary>The lock's hash (read once), "missing" when the file cannot be read, null without a lock.</summary>
    [JsonIgnore]
    public string? LockHash => LockPath is null ? null : _lockHash ??= NpmLock.Load(LockPath).Lock?.Hash ?? "missing";
}

/// <summary>
/// A fix-up after installing, for packages whose files are not where their own code looks for them:
/// files matching <see cref="Pattern"/> in <see cref="Copy"/> are copied to <see cref="To"/> (both
/// relative to the server folder). The package's files themselves are not changed.
/// </summary>
public sealed class AfterInstallStep
{
    public string Copy { get; set; } = "";
    public string To { get; set; } = "";
    public string Pattern { get; set; } = "*";
}

/// <summary>A language server that is a .NET tool (NuGet), run with the installed .NET.</summary>
public sealed class DotnetToolServer
{
    /// <summary>NuGet package id, e.g. "roslyn-language-server".</summary>
    public string Package { get; set; } = "";

    /// <summary>Exact version, or null for the latest.</summary>
    public string? Version { get; set; }

    /// <summary>Allow prerelease versions (some servers only publish those).</summary>
    public bool Prerelease { get; set; }

    /// <summary>The tool's command, e.g. "roslyn-language-server".</summary>
    public string Command { get; set; } = "";

    public List<string> Args { get; set; } = new();
}

/// <summary>One downloadable file of an <see cref="ArchiveServer"/>: where it is and its SHA-256.</summary>
[PluginApi]
public sealed class ArchiveDownload
{
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";

    /// <summary>Size in bytes, for the question to the user; 0 when unknown.</summary>
    public long Size { get; set; }
}

/// <summary>
/// A language server published as a ready-made program: a .zip or .tar.gz (or a bare executable) per
/// platform, checked against its SHA-256 and unpacked into the shared store. An archive with one top
/// folder (clangd_23.1.0/...) is unpacked without it.
/// </summary>
public sealed class ArchiveServer
{
    [PluginApi]
    public ArchiveServer()
    {
    }

    /// <summary>Name for the store folder and the install stamp, e.g. "clangd".</summary>
    [PluginApi]
    public string Package { get; set; } = "";

    [PluginApi]
    public string Version { get; set; } = "";

    /// <summary>Platform ("win-x64", "win-arm64", "linux-x64", "osx-arm64", ...) → file.</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)] // keeps the case-insensitive dictionary
    [PluginApi]
    public Dictionary<string, ArchiveDownload> Downloads { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The program inside the unpacked folder, e.g. "bin/clangd.exe" (with <see cref="Host"/>: the file it runs).</summary>
    [PluginApi]
    public string Command { get; set; } = "";

    [PluginApi]
    public List<string> Args { get; set; } = new();

    /// <summary>
    /// Programs of the system that run the package (e.g. "pwsh.exe", "%ProgramFiles%\PowerShell\7\pwsh.exe",
    /// "powershell.exe"): the first one found starts the server with <see cref="Args"/>. Empty: <see cref="Command"/> is the program.
    /// </summary>
    public List<string> Host { get; set; } = new();

    /// <summary>
    /// Paths inside the archive that are not unpacked (optional data the server does not need),
    /// "/"-separated, "*" for one path segment, e.g. "PSScriptAnalyzer/*/compatibility_profiles".
    /// </summary>
    public List<string> Exclude { get; set; } = new();

    /// <summary>Whether an archive entry ("a/b/c.txt") is under one of the <see cref="Exclude"/> paths.</summary>
    public static bool IsExcluded(string entryPath, IReadOnlyList<string> exclude)
    {
        if (exclude.Count == 0)
        {
            return false;
        }

        var segments = entryPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var pattern in exclude)
        {
            var parts = pattern.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts.Length > segments.Length)
            {
                continue;
            }

            var match = true;
            for (var i = 0; i < parts.Length && match; i++)
            {
                match = parts[i] == "*" || string.Equals(parts[i], segments[i], StringComparison.OrdinalIgnoreCase);
            }

            if (match)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>"win-x64" for this machine (the keys of <see cref="Downloads"/>), or null when unknown.</summary>
    [PluginApi]
    public static string? PlatformKey()
    {
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "osx" : null;
        var arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => "x64",
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            System.Runtime.InteropServices.Architecture.X86 => "x86",
            _ => null,
        };
        return os is null || arch is null ? null : $"{os}-{arch}";
    }

    /// <summary>The file for this machine, or null when the server is not published for it.</summary>
    public ArchiveDownload? ForThisMachine() =>
        PlatformKey() is { } key && Downloads.TryGetValue(key, out var download) && download.Url.Length > 0 && download.Sha256.Length > 0
            ? download
            : null;
}

/// <summary>How to answer a request of the server that is not part of LSP (see <see cref="ServerDefinition.Answers"/>).</summary>
public sealed class ServerAnswer
{
    public JsonNode? Result { get; set; }

    /// <summary>Told to the user, once for each start of the server.</summary>
    public string? Message { get; set; }
}

/// <summary>What a language server does differently with one compiler (see <see cref="ServerDefinition.Compilers"/>).</summary>
public sealed class ServerCompilerVariant
{
    /// <summary>The compiler's own copy of the server, relative to the compiler's folder (e.g. "bin/clangd.exe"); null: the downloaded one.</summary>
    public string? Command { get; set; }

    /// <summary>Arguments added after the server's own; <c>${compilerDir}</c> is the compiler's folder.</summary>
    public List<string> Args { get; set; } = new();
}

/// <summary>
/// The C/C++ compiler a server is started for: its id ("llvm-mingw", "msvc"), its folder (llvm-mingw: the
/// folder with bin\clang++.exe; MSVC: null) and the variables to set (MSVC: what vcvarsall.bat sets).
/// </summary>
public sealed record CompilerContext(string Id, string? Folder, IReadOnlyDictionary<string, string>? Environment)
{
    /// <summary>Same compiler in the same place (the environment follows from those).</summary>
    public bool SameAs(CompilerContext? other) =>
        other is not null && string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase)
                          && string.Equals(Folder, other.Folder, StringComparison.OrdinalIgnoreCase);
}

/// <summary>How a server starts with a compiler: <see cref="Program"/> instead of the downloaded one (null: the downloaded one), extra arguments, environment.</summary>
public sealed record CompilerLaunch(string? Program, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string>? Environment);

/// <summary>
/// A language server: which languages it handles and how to install and start it. Comes from
/// "languageServers" in a language plugin's plugin.json. In initializationOptions, settings and
/// arguments, <c>${serverDir}</c> is the folder with the server's files (shared by the plugins that use
/// the same packages) and <c>${pluginDir}</c> the plugin's own folder for the server's data (indexes, logs).
/// </summary>
public sealed class ServerDefinition
{
    [PluginApi]
    public ServerDefinition()
    {
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    [PluginApi]
    public string Id { get; set; } = "";
    [PluginApi]
    public string Name { get; set; } = "";
    [PluginApi]
    public List<string> Languages { get; set; } = new();
    [PluginApi]
    public NpmServer? Npm { get; set; }
    public DotnetToolServer? DotnetTool { get; set; }
    [PluginApi]
    public ArchiveServer? Archive { get; set; }
    public JsonObject? InitializationOptions { get; set; }

    /// <summary>
    /// Answers to the server's workspace/configuration requests: { "section": { ... } }. A request for
    /// "basedpyright.analysis" gets the object at that dotted path; unknown sections get null (the server's defaults).
    /// </summary>
    public JsonObject? Settings { get; set; }

    /// <summary>
    /// Characters that open the completion list besides the ones the server announces, e.g. "@" for CSS
    /// at-rules (the CSS server lists them, but does not ask to be called after "@").
    /// </summary>
    public List<string> CompletionTriggers { get; set; } = new();

    /// <summary>Steps after npm install (see <see cref="AfterInstallStep"/>), run again when their result is missing.</summary>
    public List<AfterInstallStep> AfterInstall { get; set; } = new();

    /// <summary>
    /// Works next to the main server of a language instead of being it (a linter: ESLint beside TypeScript). Its
    /// problems, quick fixes, completion and hover are added to the main server's; everything else (definitions,
    /// rename, symbols, folding) is asked of the main one only. A language has one main server, the first declared.
    /// </summary>
    public bool Additional { get; set; }

    /// <summary>
    /// Names of files ("*" allowed, no folders) that show the project uses this tool, e.g. "eslint.config.*": the
    /// server starts, and is offered for installing, only for files with one of them in their folder or in one
    /// above it, up to the project's root. Empty: for every file of its languages.
    /// </summary>
    public List<string> WhenFiles { get; set; } = new();

    /// <summary>
    /// npm packages that show the same as <see cref="WhenFiles"/> when a package.json names them: as a dependency of
    /// the project or as a key with the tool's settings ("prettier": { ... }).
    /// </summary>
    public List<string> WhenPackages { get; set; } = new();

    /// <summary>
    /// An additional server that formats the files instead of the main one (the project has its config, see
    /// <see cref="WhenFiles"/>). Of several the first declared is asked first; one that has no answer for the file
    /// (null) leaves it to the next.
    /// </summary>
    public bool Formats { get; set; }

    /// <summary>The server does not send its problems, it is asked for them (textDocument/diagnostic), as ESLint's.</summary>
    public bool PullDiagnostics { get; set; }

    /// <summary>
    /// The completion is abbreviations of markup and styles (Emmet): asked for only where markup or styles are
    /// written, not in the code of a script or of a .jsx/.tsx file.
    /// </summary>
    public bool Abbreviations { get; set; }

    /// <summary>Answers to the server's own requests by method, e.g. "eslint/noLibrary".</summary>
    public Dictionary<string, ServerAnswer> Answers { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Whether the project of a file uses this server (<see cref="WhenFiles"/>, <see cref="WhenPackages"/>).</summary>
    public bool AppliesTo(string filePath, string root)
    {
        if (WhenFiles.Count == 0 && WhenPackages.Count == 0)
        {
            return true;
        }

        var top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        for (var folder = Path.GetDirectoryName(Path.GetFullPath(filePath)); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            try
            {
                if (WhenFiles.Any(name => IsFileName(name) && Directory.EnumerateFiles(folder, name).Any()) || PackageNamesTool(folder))
                {
                    return true;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Not readable: as if there was nothing in it.
            }

            if (string.Equals(Path.TrimEndingDirectorySeparator(folder), top, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
        }

        return false;
    }

    /// <summary>A saved file with this name may be what the server waited for.</summary>
    public bool IsConfigFile(string path) =>
        WhenFiles.Any(name => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(name, Path.GetFileName(path)))
        || (WhenPackages.Count > 0 && string.Equals(Path.GetFileName(path), "package.json", StringComparison.OrdinalIgnoreCase));

    private bool PackageNamesTool(string folder)
    {
        var path = Path.Combine(folder, "package.json");
        if (WhenPackages.Count == 0 || !File.Exists(path))
        {
            return false;
        }

        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            return root.ValueKind == JsonValueKind.Object && WhenPackages.Any(name =>
                root.TryGetProperty(name, out _) || Has("dependencies", name) || Has("devDependencies", name));

            bool Has(string section, string name) =>
                root.TryGetProperty(section, out var list) && list.ValueKind == JsonValueKind.Object && list.TryGetProperty(name, out _);
        }
        catch (JsonException)
        {
            return false; // being edited
        }
    }

    private static bool IsFileName(string name) => name.Length > 0 && name.IndexOfAny(['/', '\\', ':']) < 0 && name != "..";

    /// <summary>What the user is told before installing (e.g. that a server is not open source), or null.</summary>
    public string? Notice { get; set; }

    /// <summary>
    /// How the server depends on the C/C++ compiler in use (the keys are compiler ids: "llvm-mingw", "msvc").
    /// A listed compiler starts the server in its environment (MSVC: what vcvarsall.bat sets); its
    /// <see cref="ServerCompilerVariant.Command"/>, when the compiler has that program, is run instead of the
    /// downloaded server (clangd of llvm-mingw finds the MinGW headers by itself, the downloaded one does not).
    /// Empty: the server does not care which compiler is used.
    /// </summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)] // keeps the case-insensitive dictionary
    public Dictionary<string, ServerCompilerVariant> Compilers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Depends on the compiler in use (see <see cref="Compilers"/>).</summary>
    public bool UsesCompiler => Compilers.Count > 0;

    /// <summary>
    /// What changes with this compiler: the program (the compiler's own copy of the server, when it has
    /// one), the extra arguments (<c>${compilerDir}</c> filled in) and the environment. Null when the
    /// compiler is not listed, so the server starts as usual.
    /// </summary>
    public CompilerLaunch? LaunchWith(CompilerContext? compiler, Func<string, bool> fileExists)
    {
        if (compiler is null || !Compilers.TryGetValue(compiler.Id, out var variant))
        {
            return null;
        }

        string? program = null;
        if (variant.Command is { Length: > 0 } command && compiler.Folder is { Length: > 0 } folder
            && !Path.IsPathRooted(command) && !command.Split('/', '\\').Contains(".."))
        {
            var path = Path.GetFullPath(Path.Combine(folder, command));
            program = fileExists(path) ? path : null;
        }

        var args = variant.Args
            .Select(a => a.Replace("${compilerDir}", (compiler.Folder ?? "").Replace('\\', '/'), StringComparison.Ordinal))
            .ToList();
        return new CompilerLaunch(program, args, compiler.Environment);
    }

    /// <summary>The plugin this server belongs to (set by <see cref="LanguageRegistry"/>); it is installed in that plugin's folder.</summary>
    [JsonIgnore]
    [PluginApi]
    public string PluginId { get; set; } = "";

    /// <summary>Has what is needed to install and start it.</summary>
    public bool IsValid => Id.Length > 0 && Languages.Count > 0
                           && (Npm is { BinPackage.Length: > 0 }
                               || DotnetTool is { Package.Length: > 0, Command.Length: > 0 }
                               || Archive is { Package.Length: > 0, Version.Length: > 0, Command.Length: > 0, Downloads.Count: > 0 });

    /// <summary>Needs the IDE's Node.js runtime.</summary>
    public bool NeedsNode => Npm is not null;

    /// <summary>The store section the files go to: "npm", "dotnet" or "archive".</summary>
    public string StoreKind => Npm is not null ? "npm" : Archive is not null ? "archive" : "dotnet";

    /// <summary>What gets installed, for the question to the user and the install stamp.</summary>
    public string PackageList => Npm is { } npm
        ? string.Join(" ", npm.Packages) + (npm.OmitOptional ? " --omit=optional" : "")
        : DotnetTool is { } tool
            ? tool.Package + (tool.Version is { } v ? "@" + v : tool.Prerelease ? "@prerelease" : "")
            : Archive is { } archive
                ? $"{archive.Package}@{archive.Version}"
                : "";

    /// <summary>
    /// What a store folder and the install stamps are keyed by: the packages, and for a locked npm set the lock's
    /// hash too, so a new lock (or the first one) installs a fresh copy instead of keeping an unpinned tree.
    /// </summary>
    public string InstallKey => Npm?.LockHash is { } hash ? $"{PackageList} lock-{hash}" : PackageList;

    public static List<ServerDefinition> LoadAll(string folder)
    {
        var list = new List<ServerDefinition>();
        if (!Directory.Exists(folder))
        {
            return list;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var definition = JsonSerializer.Deserialize<ServerDefinition>(File.ReadAllText(file), JsonOptions);
                if (definition is { IsValid: true })
                {
                    if (definition.Name.Length == 0)
                    {
                        definition.Name = definition.Id;
                    }

                    list.Add(definition);
                }
            }
            catch (Exception)
            {
                // A broken pack must not break the others.
            }
        }

        return list;
    }

    /// <summary>initializationOptions with ${serverDir} filled in; null when there are none.</summary>
    public JsonNode? InitializationOptionsFor(string serverDir, string pluginDir) => Expand(InitializationOptions, serverDir, pluginDir);

    /// <summary>
    /// The answer to one workspace/configuration item: the settings at the dotted <paramref name="section"/>
    /// ("basedpyright.analysis"), the whole settings for an empty section, null when there is nothing.
    /// </summary>
    /// <param name="root">The project's folder, for <c>${workspaceFolder}</c>, <c>${workspaceFolderName}</c> and <c>${workspaceFolderUri}</c>.</param>
    public JsonNode? SettingsFor(string? section, string serverDir, string pluginDir, IReadOnlyList<JsonObject>? extras = null, string? root = null)
    {
        if (ServerSettingsExtras.Merge(Expand(Settings, serverDir, pluginDir, root) as JsonObject, extras ?? []) is not { } settings)
        {
            return null;
        }

        if (string.IsNullOrEmpty(section))
        {
            return settings;
        }

        if (settings[section] is { } exact)
        {
            return exact.DeepClone(); // a key that itself contains dots
        }

        JsonNode? node = settings;
        foreach (var part in section.Split('.'))
        {
            node = node is JsonObject obj ? obj[part] : null;
            if (node is null)
            {
                return null;
            }
        }

        return node.DeepClone();
    }

    /// <summary>Command line arguments with ${serverDir} filled in.</summary>
    public List<string> ArgsFor(string serverDir, string pluginDir) =>
        (Npm?.Args ?? DotnetTool?.Args ?? Archive?.Args ?? new List<string>())
        .Select(a => a.Replace("${serverDir}", serverDir, StringComparison.Ordinal).Replace("${pluginDir}", pluginDir, StringComparison.Ordinal))
        .ToList();

    private static JsonNode? Expand(JsonObject? json, string serverDir, string pluginDir, string? root = null)
    {
        if (json is null)
        {
            return null;
        }

        var text = json.ToJsonString()
            .Replace("${serverDir}", serverDir.Replace("\\", "/"), StringComparison.Ordinal)
            .Replace("${pluginDir}", pluginDir.Replace("\\", "/"), StringComparison.Ordinal);
        if (root is not null)
        {
            var folder = Path.TrimEndingDirectorySeparator(root);
            text = text.Replace("${workspaceFolder}", folder.Replace("\\", "/"), StringComparison.Ordinal)
                .Replace("${workspaceFolderName}", Path.GetFileName(folder), StringComparison.Ordinal)
                .Replace("${workspaceFolderUri}", new Uri(folder).AbsoluteUri, StringComparison.Ordinal);
        }

        return JsonNode.Parse(text);
    }
}
