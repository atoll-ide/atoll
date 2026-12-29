using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Languages;
using Atoll.Core.Localization;
using Atoll.Core.Settings;

namespace Atoll.Languages.Lsp;

/// <summary>How to start an installed server.</summary>
public sealed record ServerLaunch([property: Atoll.Core.PluginApi] string FileName, [property: Atoll.Core.PluginApi] IReadOnlyList<string> Arguments);

/// <summary>
/// Installs language servers for the language plugins, never globally, and tells how to start them.
/// <para>
/// The files of a package set (e.g. "vscode-langservers-extracted@4.10.0") are kept once, in the shared
/// store %APPDATA%\Atoll\packages\&lt;npm|dotnet&gt;\&lt;packages&gt;, however many plugins use them.
/// Each plugin that uses a set leaves a reference in it (.users\&lt;plugin&gt;+&lt;server&gt;) and has its own
/// data folder %APPDATA%\Atoll\plugins\&lt;plugin&gt;\servers\&lt;server&gt; (stamp, indexes, logs).
/// Installing a set that another plugin already has only adds a reference; removing a server removes
/// the plugin's reference and data, and the files go when no plugin refers to them any more.
/// </para>
/// npm packages are installed and run with the IDE's own Node.js (<see cref="NodeRuntime"/>);
/// .NET tools with the installed .NET SDK ("dotnet tool update --tool-path"). Installing is started only by the user.
/// </summary>
public sealed class ServerInstaller
{
    /// <summary>
    /// The package list a set was installed with: in the store folder (the files are complete) and in the
    /// plugin's data folder (what the plugin uses). When the plugin asks for other packages (a new pinned
    /// version), its server counts as outdated and is offered again.
    /// </summary>
    private const string StampFile = "ide-packages.txt";

    private const string UsersFolder = ".users";

    private readonly string _pluginsDataFolder;
    private readonly string _packagesFolder;
    private readonly NodeRuntime _node;
    private readonly HttpClient _http;

    /// <param name="pluginsDataFolder">%APPDATA%\Atoll\plugins: one folder per plugin for its own data.</param>
    /// <param name="packagesFolder">%APPDATA%\Atoll\packages: the shared store of server files.</param>
    /// <param name="http">For archive servers; the shared client by default.</param>
    [Atoll.Core.PluginApi]
    public ServerInstaller(string pluginsDataFolder, string packagesFolder, NodeRuntime node, HttpClient? http = null)
    {
        _pluginsDataFolder = pluginsDataFolder;
        _packagesFolder = packagesFolder;
        _node = node;
        _http = http ?? VerifiedDownload.Http;
    }

    [Atoll.Core.PluginApi]
    public NodeRuntime Node => _node;

    /// <summary>The plugin's own folder for its servers' data.</summary>
    public string PluginFolderOf(ServerDefinition definition) =>
        Path.Combine(_pluginsDataFolder, definition.PluginId.Length > 0 ? definition.PluginId : "_", "servers");

    /// <summary>The server's data in its plugin's folder (${pluginDir}): stamp, indexes, logs.</summary>
    public string DataFolderOf(ServerDefinition definition) => Path.Combine(PluginFolderOf(definition), definition.Id);

    /// <summary>The shared store folder with the server's files (${serverDir}).</summary>
    [Atoll.Core.PluginApi]
    public string FolderOf(ServerDefinition definition) =>
        Path.Combine(_packagesFolder, definition.StoreKind, StoreKey(definition.InstallKey));

    /// <summary>"typescript-language-server typescript@6" → "typescript-language-server+typescript@6" (a safe folder name).</summary>
    public static string StoreKey(string packageList)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var key = new string(packageList.Trim().Select(c => c == ' ' || c == '/' || invalid.Contains(c) ? '+' : c).ToArray());
        return key.Length == 0 ? "_" : key;
    }

    private string ReferenceOf(ServerDefinition definition) =>
        Path.Combine(FolderOf(definition), UsersFolder, $"{(definition.PluginId.Length > 0 ? definition.PluginId : "_")}+{definition.Id}");

    /// <summary>The store has the files and the plugin refers to them.</summary>
    [Atoll.Core.PluginApi]
    public bool IsInstalled(ServerDefinition definition) => IsInStore(definition) && File.Exists(ReferenceOf(definition));

    /// <summary>Another plugin already brought these files: installing only adds a reference, nothing is downloaded.</summary>
    public bool IsInStore(ServerDefinition definition) =>
        HasFiles(definition) && ReadStamp(FolderOf(definition)) == definition.InstallKey;

    /// <summary>The plugin used other packages before (an older pinned version).</summary>
    public bool IsOutdated(ServerDefinition definition) =>
        !IsInstalled(definition) && ReadStamp(DataFolderOf(definition)) is { } used && used != definition.InstallKey;

    private bool HasFiles(ServerDefinition definition) =>
        definition.Npm is not null ? FindBinScript(definition) is not null
        : definition.Archive is not null ? FindArchiveExecutable(definition) is not null
        : FindToolExecutable(definition) is not null;

    private static string? ReadStamp(string folder)
    {
        try
        {
            var path = Path.Combine(folder, StampFile);
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>The plugin now uses the store set; a set it used before (another version) is let go.</summary>
    private void AddReference(ServerDefinition definition)
    {
        var dataFolder = DataFolderOf(definition);
        if (ReadStamp(dataFolder) is { } previous && previous != definition.InstallKey)
        {
            var old = Path.Combine(_packagesFolder, definition.StoreKind, StoreKey(previous));
            DropReference(old, Path.GetFileName(ReferenceOf(definition)));
        }

        var reference = ReferenceOf(definition);
        Directory.CreateDirectory(Path.GetDirectoryName(reference)!);
        File.WriteAllText(reference, "");
        Directory.CreateDirectory(dataFolder);
        File.WriteAllText(Path.Combine(dataFolder, StampFile), definition.InstallKey);
    }

    /// <summary>Removes a plugin's reference from a store set; the set itself goes when nobody refers to it.</summary>
    private static void DropReference(string storeFolder, string referenceName)
    {
        var users = Path.Combine(storeFolder, UsersFolder);
        var reference = Path.Combine(users, referenceName);
        if (File.Exists(reference))
        {
            File.Delete(reference);
        }

        if (Directory.Exists(storeFolder) && (!Directory.Exists(users) || !Directory.EnumerateFiles(users).Any()))
        {
            Directory.Delete(storeFolder, recursive: true);
        }
    }

    /// <summary>
    /// Earlier versions kept a full copy of the server in %APPDATA%\Atoll\servers\&lt;id&gt; or in the
    /// plugin's folder. Such a copy moves into the shared store when the store does not have it yet,
    /// otherwise the copy is deleted; the plugin then refers to the store. Nothing is downloaded again.
    /// The plugin's own data (indexes, logs) stays in its folder.
    /// </summary>
    public void AdoptOldCopies(ServerDefinition definition, string legacyServersFolder)
    {
        if (definition.Archive is not null)
        {
            return; // archive servers came after the store: there are no old copies
        }

        foreach (var folder in new[] { Path.Combine(legacyServersFolder, definition.Id), DataFolderOf(definition) })
        {
            try
            {
                var binaries = new[] { "node_modules", "package.json", "package-lock.json", ".store" }
                    .Select(n => Path.Combine(folder, n))
                    .Concat(Directory.Exists(folder)
                        ? Directory.EnumerateFiles(folder, "*.cmd").Concat(Directory.EnumerateFiles(folder, "*.exe"))
                        : Enumerable.Empty<string>())
                    .Where(p => File.Exists(p) || Directory.Exists(p))
                    .ToList();
                if (binaries.Count == 0)
                {
                    continue;
                }

                var stamp = ReadStamp(folder);
                var store = FolderOf(definition);
                if (stamp == definition.InstallKey && !IsInStore(definition))
                {
                    Directory.CreateDirectory(store);
                    foreach (var path in binaries)
                    {
                        var target = Path.Combine(store, Path.GetFileName(path));
                        if (Directory.Exists(path))
                        {
                            Directory.Move(path, target);
                        }
                        else
                        {
                            File.Move(path, target, overwrite: true);
                        }
                    }

                    File.WriteAllText(Path.Combine(store, StampFile), definition.InstallKey);
                }
                else
                {
                    foreach (var path in binaries)
                    {
                        if (Directory.Exists(path))
                        {
                            Directory.Delete(path, recursive: true);
                        }
                        else
                        {
                            File.Delete(path);
                        }
                    }
                }

                if (stamp == definition.InstallKey && IsInStore(definition))
                {
                    AddReference(definition);
                }

                if (folder != DataFolderOf(definition))
                {
                    MoveData(folder, DataFolderOf(definition));
                }
            }
            catch (IOException)
            {
                // In use or locked: it will be offered for installation instead.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        if (Directory.Exists(legacyServersFolder) && !Directory.EnumerateFileSystemEntries(legacyServersFolder).Any())
        {
            Directory.Delete(legacyServersFolder);
        }
    }

    /// <summary>What is left in an old folder (logs, indexes) moves to the plugin's data folder; the old folder goes.</summary>
    private static void MoveData(string from, string to)
    {
        if (!Directory.Exists(from))
        {
            return;
        }

        Directory.CreateDirectory(to);
        foreach (var entry in Directory.EnumerateFileSystemEntries(from).ToList())
        {
            var target = Path.Combine(to, Path.GetFileName(entry));
            if (Path.GetFileName(entry) == StampFile || File.Exists(target) || Directory.Exists(target))
            {
                continue;
            }

            if (Directory.Exists(entry))
            {
                Directory.Move(entry, target);
            }
            else
            {
                File.Move(entry, target);
            }
        }

        Directory.Delete(from, recursive: true);
    }

    /// <summary>
    /// The plugin's "remove server": its reference and data go; the shared files go too when no other
    /// plugin uses them. Returns an error, or null.
    /// </summary>
    public string? Uninstall(ServerDefinition definition)
    {
        try
        {
            DropReference(FolderOf(definition), Path.GetFileName(ReferenceOf(definition)));
            var data = DataFolderOf(definition);
            if (Directory.Exists(data))
            {
                Directory.Delete(data, recursive: true);
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>Other plugins that use the same files (for the "remove" question).</summary>
    public IReadOnlyList<string> OtherUsersOf(ServerDefinition definition)
    {
        var users = Path.Combine(FolderOf(definition), UsersFolder);
        var own = Path.GetFileName(ReferenceOf(definition));
        return Directory.Exists(users)
            ? Directory.EnumerateFiles(users).Select(Path.GetFileName).Where(n => n != own).Select(n => n!.Split('+')[0]).ToList()
            : Array.Empty<string>();
    }

    // ---------- Starting ----------

    /// <summary>
    /// Runs the plugin's after-install steps whose result is missing (copying files to where the
    /// package's own code looks for them). Cheap when all is in place; also fixes servers installed
    /// before a step was added to the plugin.
    /// </summary>
    public void EnsureAfterInstall(ServerDefinition definition)
    {
        var folder = FolderOf(definition);
        foreach (var step in definition.AfterInstall)
        {
            try
            {
                var from = Path.GetFullPath(Path.Combine(folder, step.Copy));
                var to = Path.GetFullPath(Path.Combine(folder, step.To));
                // Both must stay inside the server folder.
                if (!from.StartsWith(folder, StringComparison.OrdinalIgnoreCase) || !to.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
                    || !Directory.Exists(from))
                {
                    continue;
                }

                var files = Directory.GetFiles(from, step.Pattern);
                if (files.Length == 0 || (Directory.Exists(to) && files.All(f => File.Exists(Path.Combine(to, Path.GetFileName(f))))))
                {
                    continue;
                }

                Directory.CreateDirectory(to);
                foreach (var file in files)
                {
                    File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // The server still starts, just without what the step adds.
            }
        }
    }

    /// <summary>How to start the installed server, or null with the reason.</summary>
    [Atoll.Core.PluginApi]
    public (ServerLaunch? Launch, string? Problem) FindLaunch(ServerDefinition definition)
    {
        var folder = FolderOf(definition);
        EnsureAfterInstall(definition);
        if (definition.Npm is not null)
        {
            if (_node.NodePath is not { } node)
            {
                return (null, L.T("installer.noNode", "the IDE's Node.js is missing"));
            }

            if (FindBinScript(definition) is not { } script)
            {
                return (null, L.T("installer.serverMissing", "the server was not found, install it again"));
            }

            if (definition.Npm.Script is { Length: > 0 })
            {
                if (definition.Npm.ScriptPath is not { } own || !File.Exists(own))
                {
                    return (null, L.T("installer.scriptMissing", "the plugin's file {0} is missing, install the plugin again", definition.Npm.Script));
                }

                script = own;
            }

            var arguments = new List<string> { script };
            arguments.AddRange(definition.ArgsFor(folder, DataFolderOf(definition)));
            return (new ServerLaunch(node, arguments), null);
        }

        if (definition.Archive is { } archive)
        {
            if (FindArchiveExecutable(definition) is not { } program)
            {
                return (null, L.T("installer.serverMissing", "the server was not found, install it again"));
            }

            if (archive.Host.Count > 0)
            {
                return FindHost(archive.Host) is { } host
                    ? (new ServerLaunch(host, definition.ArgsFor(folder, DataFolderOf(definition))), null)
                    : (null, L.T("installer.noProgram", "no program to start was found:") + string.Join(L.T("installer.or", " or"), archive.Host.Select(Path.GetFileName).Distinct()));
            }

            return (new ServerLaunch(Startable(program), definition.ArgsFor(folder, DataFolderOf(definition))), null);
        }

        if (FindToolExecutable(definition) is not { } executable)
        {
            return (null, L.T("installer.serverMissing", "the server was not found, install it again"));
        }

        // A framework-dependent tool's entry point is a .dll: run it with dotnet.
        if (executable.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            if (FindDotnet() is not { } dotnet)
            {
                return (null, L.T("installer.noDotnet", "the .NET SDK was not found"));
            }

            var withDll = new List<string> { executable };
            withDll.AddRange(definition.ArgsFor(folder, DataFolderOf(definition)));
            return (new ServerLaunch(dotnet, withDll), null);
        }

        return (new ServerLaunch(Startable(executable), definition.ArgsFor(folder, DataFolderOf(definition))), null);
    }

    /// <summary>
    /// The first of the programs that exists: an absolute path (environment variables expanded) or a
    /// name looked up in PATH. Null when none is found.
    /// </summary>
    public static string? FindHost(IEnumerable<string> candidates)
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var candidate in candidates)
        {
            var expanded = Environment.ExpandEnvironmentVariables(candidate);
            if (Path.IsPathRooted(expanded))
            {
                if (File.Exists(expanded))
                {
                    return expanded;
                }

                continue;
            }

            foreach (var folder in folders)
            {
                try
                {
                    var path = Path.Combine(folder, expanded);
                    if (File.Exists(path))
                    {
                        return path;
                    }
                }
                catch (ArgumentException)
                {
                    // A broken PATH entry.
                }
            }
        }

        return null;
    }

    /// <summary>The JS file to run with node: the "bin" of the server package.</summary>
    public string? FindBinScript(ServerDefinition definition)
    {
        if (definition.Npm is not { } npm)
        {
            return null;
        }

        var packageDir = Path.Combine(FolderOf(definition), "node_modules", npm.BinPackage);
        return ResolveBin(packageDir, npm.BinPackage, npm.Bin);
    }

    /// <summary>The program of an archive server in its store folder (it must stay inside), or null.</summary>
    public string? FindArchiveExecutable(ServerDefinition definition)
    {
        if (definition.Archive is not { } archive)
        {
            return null;
        }

        var folder = Path.GetFullPath(FolderOf(definition));
        var path = Path.GetFullPath(Path.Combine(folder, archive.Command));
        return path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
    }

    /// <summary>
    /// The .NET tool's program in the server folder (dotnet tool install --tool-path puts it there).
    /// Usually an .exe shim; tools that ship a separate package per platform get a .cmd shim instead,
    /// whose target in .store is used directly (no cmd.exe in between).
    /// </summary>
    public string? FindToolExecutable(ServerDefinition definition)
    {
        if (definition.DotnetTool is not { } tool)
        {
            return null;
        }

        var folder = FolderOf(definition);
        var name = OperatingSystem.IsWindows() ? tool.Command + ".exe" : tool.Command;
        var path = Path.Combine(folder, name);
        if (File.Exists(path))
        {
            return path;
        }

        var shim = Path.Combine(folder, tool.Command + ".cmd");
        return File.Exists(shim) ? TargetOfShim(File.ReadAllText(shim), folder) : null;
    }

    /// <summary>
    /// Windows cannot start a program whose path is 260 characters or longer, and a .NET tool's
    /// program sits deep in .store (around 190 characters under %APPDATA% already). Such a path is
    /// replaced by its short 8.3 form; when the volume has no short names it stays as it is.
    /// </summary>
    public static string Startable(string path)
    {
        if (!OperatingSystem.IsWindows() || path.Length < 260)
        {
            return path;
        }

        var buffer = new System.Text.StringBuilder(1024);
        var length = GetShortPathName(@"\\?\" + path, buffer, buffer.Capacity);
        if (length <= 0 || length >= buffer.Capacity)
        {
            return path;
        }

        var shortPath = buffer.ToString();
        return shortPath.StartsWith(@"\\?\", StringComparison.Ordinal) ? shortPath[4..] : shortPath;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern int GetShortPathName(string longPath, System.Text.StringBuilder shortPath, int bufferLength);

    /// <summary>
    /// The program a dotnet tool .cmd shim starts: the first quoted path after %~dp0 (the shim's folder),
    /// e.g. "%~dp0.store\x\1.0\x.win-x64\1.0\tools\net10.0\win-x64\x.exe" %*. Null when there is none or it is missing.
    /// </summary>
    public static string? TargetOfShim(string shim, string folder)
    {
        var match = System.Text.RegularExpressions.Regex.Match(shim, "\"%~dp0([^\"]+)\"");
        if (!match.Success)
        {
            return null;
        }

        var target = Path.GetFullPath(Path.Combine(folder, match.Groups[1].Value));
        return File.Exists(target) ? target : null;
    }

    /// <summary>Reads "bin" of package.json: a string, or an object of name → path.</summary>
    public static string? ResolveBin(string packageDir, string packageName, string? binName)
    {
        var packageJson = Path.Combine(packageDir, "package.json");
        if (!File.Exists(packageJson))
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(packageJson));
            if (!json.RootElement.TryGetProperty("bin", out var bin))
            {
                return null;
            }

            string? relative = null;
            if (bin.ValueKind == JsonValueKind.String)
            {
                relative = bin.GetString();
            }
            else if (bin.ValueKind == JsonValueKind.Object)
            {
                var entries = bin.EnumerateObject().ToList();
                var shortName = packageName.Split('/').Last();
                relative = (entries.FirstOrDefault(e => e.Name == (binName ?? shortName)).Value is { ValueKind: JsonValueKind.String } named
                        ? named
                        : entries.FirstOrDefault().Value)
                    .GetString();
            }

            if (string.IsNullOrEmpty(relative))
            {
                return null;
            }

            var path = Path.GetFullPath(Path.Combine(packageDir, relative));
            return File.Exists(path) ? path : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---------- Installing ----------

    /// <summary>dotnet from PATH or the default install folder; null when the .NET SDK is not installed.</summary>
    public static string? FindDotnet()
    {
        var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (OperatingSystem.IsWindows())
        {
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"));
        }

        foreach (var folder in folders)
        {
            try
            {
                var path = Path.Combine(folder.Trim('"'), name);
                if (File.Exists(path))
                {
                    return path;
                }
            }
            catch (ArgumentException)
            {
                // a malformed PATH entry
            }
        }

        return null;
    }

    /// <summary>
    /// "node npm-cli.js ci …" (with the plugin's lock) or "install …" for a server's packages: into its own
    /// folder, no audit or funding messages, no install scripts unless the server allows them (docs/SECURITY.md, S6).
    /// </summary>
    public static List<string> NpmInstallArguments(string npmCli, string folder, NpmServer npm)
    {
        // With a lock: "npm ci" installs the locked tree and checks every package's SHA-512, or fails.
        var locked = npm.LockPath is not null;
        var arguments = new List<string> { npmCli, locked ? "ci" : "install", "--no-audit", "--no-fund", "--loglevel=error", "--prefix", folder };
        if (!locked)
        {
            arguments.AddRange(npm.Packages);
        }

        if (npm.OmitOptional)
        {
            arguments.Add("--omit=optional");
        }

        if (!npm.AllowInstallScripts)
        {
            arguments.Add("--ignore-scripts");
        }

        return arguments;
    }

    /// <summary>Installs (or updates) the server's packages into its folder. Returns null on success, or the error text.</summary>
    [Atoll.Core.PluginApi]
    public async Task<string?> InstallAsync(ServerDefinition definition, CancellationToken cancellationToken)
    {
        // Two windows may want the same server at once: the second waits and finds it installed.
        using var turn = await SharedLock.WaitForFileAsync(FolderOf(definition) + ".lock", cancellationToken);
        if (IsInStore(definition))
        {
            AddReference(definition); // another plugin brought the same files: nothing to download
            return null;
        }

        var folder = FolderOf(definition);
        Directory.CreateDirectory(folder);

        string? error;
        if (definition.Npm is { } npm)
        {
            if (_node.NodePath is not { } node || _node.NpmCliPath is not { } npmCli)
            {
                return L.T("installer.noNode", "the IDE's Node.js is missing");
            }

            var packageJson = Path.Combine(folder, "package.json");
            if (npm.LockPath is { } lockPath)
            {
                // The plugin's lock and the package.json that matches it: "npm ci" refuses anything else.
                var (npmLock, problem) = NpmLock.Load(lockPath);
                if (npmLock is null)
                {
                    return problem;
                }

                if (npmLock.Problems(npm) is { Count: > 0 } problems)
                {
                    return L.T("installer.badLock", "the plugin's lock file cannot be used: {0}", string.Join("; ", problems));
                }

                await File.WriteAllTextAsync(packageJson, npmLock.PackageJson(), cancellationToken);
                File.Copy(lockPath, Path.Combine(folder, "package-lock.json"), overwrite: true);
            }

            // A package.json of our own keeps npm from walking up into other folders.
            else if (!File.Exists(packageJson))
            {
                await File.WriteAllTextAsync(packageJson, $"{{ \"name\": \"ide-server-{definition.Id}\", \"private\": true }}\n", cancellationToken);
            }

            error = await RunAsync(node, NpmInstallArguments(npmCli, folder, npm), folder, "npm", cancellationToken);
        }
        else if (definition.DotnetTool is { } tool)
        {
            if (FindDotnet() is not { } dotnet)
            {
                return L.T("installer.noDotnet", "the .NET SDK was not found");
            }

            // "update" installs the tool when it is not there yet, and moves an old one to the asked version.
            var arguments = new List<string> { "tool", "update", tool.Package, "--tool-path", folder };
            if (tool.Version is { } version)
            {
                arguments.AddRange(new[] { "--version", version });
            }

            // dotnet refuses --prerelease next to an exact --version; it is only needed for "the latest".
            else if (tool.Prerelease)
            {
                arguments.Add("--prerelease");
            }

            error = await RunAsync(dotnet, arguments, folder, "dotnet tool", cancellationToken);
        }
        else if (definition.Archive is { } archive)
        {
            error = await InstallArchiveAsync(archive, folder, cancellationToken);
        }
        else
        {
            return L.T("installer.noHow", "the server description does not say how to install it");
        }

        if (error is not null)
        {
            return error;
        }

        if (!HasFiles(definition))
        {
            return L.T("installer.noEntry", "the packages are installed, but the server's start file was not found");
        }

        EnsureAfterInstall(definition);

        await File.WriteAllTextAsync(Path.Combine(folder, StampFile), definition.InstallKey, CancellationToken.None);
        AddReference(definition);
        return null;
    }

    /// <summary>Downloads the archive for this machine, checks its SHA-256 and unpacks it into the store folder.</summary>
    private async Task<string?> InstallArchiveAsync(ArchiveServer archive, string folder, CancellationToken cancellationToken)
    {
        if (archive.ForThisMachine() is not { } download)
        {
            return L.T("installer.noPlatform", "the server is not released for this system");
        }

        var file = folder + ".download";
        try
        {
            if (await VerifiedDownload.DownloadAsync(_http, download.Url, download.Sha256, file, cancellationToken) is { } error)
            {
                return error;
            }

            var kind = VerifiedDownload.KindOf(download.Url);
            await Task.Run(() => VerifiedDownload.Unpack(file, kind, folder, Path.GetFileName(archive.Command), archive.Exclude), cancellationToken);
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    /// <summary>Runs an installer without a shell and window; null when it exits with 0, else its last error lines.</summary>
    private static async Task<string?> RunAsync(string fileName, IEnumerable<string> arguments, string workingDirectory, string what,
        CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        // .NET: no telemetry from the install command, no first-run banner.
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";

        using var process = Process.Start(info);
        if (process is null)
        {
            return L.T("installer.cannotRun", "could not start {0}", what);
        }

        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return L.T("installer.timeout", "{0} did not finish within 10 minutes", what);
        }

        var errors = new StringBuilder(await stderr);
        var output = await stdout;
        if (process.ExitCode == 0)
        {
            return null;
        }

        var text = errors.ToString().Trim();
        if (text.Length == 0)
        {
            text = output.Trim();
        }

        return text.Length == 0 ? L.T("installer.exitCode", "{0} exited with code {1}", what, process.ExitCode) : LastLines(text, 4);
    }

    private static string LastLines(string text, int count) =>
        string.Join("\n", text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(count));
}
