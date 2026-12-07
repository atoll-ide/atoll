using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Atoll.Core.Localization;

namespace Atoll.Core.Plugins;

/// <summary>What a plugin package says about itself, read before anything is unpacked.</summary>
/// <param name="Programs">
/// Programs the plugin declares (language servers, tools) — the IDE downloads and runs them later, with the
/// user's consent: a plugin "without code" is not harmless when it has some (docs/SECURITY.md, S8).
/// </param>
public sealed record PackageInfo(
    string Id,
    string Name,
    string Version,
    int ApiVersion,
    bool HasCode,
    int FileCount,
    long UnpackedBytes,
    IReadOnlyList<string>? Programs = null)
{
    public IReadOnlyList<string> DeclaredPrograms => Programs ?? [];
}

/// <summary>How an install went.</summary>
/// <param name="Folder">Where the plugin lives (or will live after the restart).</param>
/// <param name="NeedsRestart">The old version is in use (its code is loaded): the new one takes its place at the next start.</param>
public sealed record InstallResult(PackageInfo Package, string Folder, bool NeedsRestart);

/// <summary>
/// Plugin packages: a <c>.zip</c> with <c>plugin.json</c> at its root (or inside one top folder, as
/// zipping a folder makes it). Checked before unpacking: a known id, an API this IDE speaks, no file
/// outside the plugin's folder, sane sizes. Installed into <c>&lt;plugins&gt;\&lt;id&gt;\</c>.
/// </summary>
public static partial class PluginPackage
{
    public const long MaxUnpackedBytes = 1L << 30; // 1 GB: a language server bundle can be big, a bomb is bigger
    public const int MaxFiles = 50_000;

    /// <summary>A folder being replaced: the new version waits here until the next start.</summary>
    public const string PendingSuffix = ".pending";

    /// <summary>File inside a plugin folder that asks to delete it at the next start (its code was in use).</summary>
    public const string RemoveMarker = ".remove";

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{0,63}$")]
    private static partial Regex IdPattern();

    public static bool IsValidId(string id) => IdPattern().IsMatch(id) && !id.Contains("..");

    /// <summary>Reads and checks the package.</summary>
    /// <param name="supportedApi">The newest plugin API this IDE speaks.</param>
    /// <exception cref="InvalidDataException">Not a package this IDE can install; the message says why, for the user.</exception>
    public static PackageInfo Inspect(string zipPath, int supportedApi)
    {
        using var zip = Open(zipPath);
        return Inspect(zip, supportedApi, out _);
    }

    private static ZipArchive Open(string zipPath)
    {
        try
        {
            return ZipFile.OpenRead(zipPath);
        }
        catch (InvalidDataException)
        {
            throw new InvalidDataException(L.T("package.notZip", "this is not a .zip archive, or it is damaged"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidDataException(L.T("package.cannotOpen", "could not open the file: {0}", e.Message));
        }
    }

    private static PackageInfo Inspect(ZipArchive zip, int supportedApi, out string prefix)
    {
        var files = zip.Entries.Where(e => !IsFolderEntry(e)).ToList();
        if (files.Count == 0)
        {
            throw new InvalidDataException(L.T("package.empty", "the archive is empty"));
        }

        if (files.Count > MaxFiles)
        {
            throw new InvalidDataException(L.T("package.tooManyFiles", "the archive has more than {0:N0} files", MaxFiles));
        }

        var unpacked = 0L;
        foreach (var entry in zip.Entries)
        {
            _ = SafeRelativePath(entry.FullName); // throws for "../", "C:\", "/etc"
            unpacked += entry.Length;
        }

        if (unpacked > MaxUnpackedBytes)
        {
            throw new InvalidDataException(L.T("package.tooBig", "more than {0:N0} MB after unpacking", MaxUnpackedBytes / (1 << 20)));
        }

        var top = ManifestPrefix(files);
        prefix = top;
        var manifestEntry = files.First(e => Normalize(e.FullName) == top + "plugin.json");
        if (manifestEntry.Length > 1 << 20)
        {
            throw new InvalidDataException(L.T("package.manifestTooBig", "plugin.json is too large"));
        }

        JsonDocument manifest;
        try
        {
            using var reader = new StreamReader(manifestEntry.Open());
            manifest = JsonDocument.Parse(reader.ReadToEnd(), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException e)
        {
            throw new InvalidDataException(L.T("package.manifestNotJson", "plugin.json is not JSON ({0})", e.Message));
        }

        using (manifest)
        {
            var root = manifest.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(L.T("package.manifestNotObject", "plugin.json is not an object"));
            }

            var id = Str(root, "id") ?? "";
            if (!IsValidId(id))
            {
                throw new InvalidDataException(id.Length == 0
                    ? L.T("plugin.manifest.noId", "plugin.json has no id")
                    : L.T("package.badId", "the id “{0}” does not fit: only lowercase Latin letters, digits, dot and hyphen", id));
            }

            var api = root.TryGetProperty("apiVersion", out var apiValue) && apiValue.TryGetInt32(out var parsed) ? parsed : 1;
            if (api > supportedApi)
            {
                throw new InvalidDataException(L.T("plugin.manifest.newerIde", "the plugin needs a newer IDE (API {0}; this IDE knows up to {1})", api, supportedApi));
            }

            if (api < 1)
            {
                throw new InvalidDataException(L.T("package.badApi", "invalid apiVersion: {0}", api));
            }

            var assembly = Str(root, "assembly") ?? "";
            if (assembly.Length > 0 && files.All(e => Normalize(e.FullName) != top + Normalize(assembly)))
            {
                throw new InvalidDataException(L.T("package.noAssembly", "the archive has no {0} named in plugin.json", assembly));
            }

            return new PackageInfo(id, Str(root, "name") is { Length: > 0 } name ? name : id, Str(root, "version") ?? "",
                api, assembly.Length > 0 || root.TryGetProperty("process", out _), files.Count, unpacked, DeclaredPrograms(root));
        }
    }

    /// <summary>
    /// What "contributes" asks the IDE to download and run: language servers (with where they come from)
    /// and tools. Shown before installing, so "only data" is not mistaken for "runs nothing".
    /// </summary>
    internal static List<string> DeclaredPrograms(JsonElement root)
    {
        var programs = new List<string>();
        if (!root.TryGetProperty("contributes", out var contributes) || contributes.ValueKind != JsonValueKind.Object)
        {
            return programs;
        }

        if (contributes.TryGetProperty("languageServers", out var servers) && servers.ValueKind == JsonValueKind.Array)
        {
            foreach (var server in servers.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object))
            {
                var name = Str(server, "name") ?? Str(server, "id") ?? L.T("package.server", "server");
                string? source = null;
                if (server.TryGetProperty("npm", out var npm) && npm.TryGetProperty("packages", out var packages) && packages.ValueKind == JsonValueKind.Array)
                {
                    source = "npm: " + string.Join(", ", packages.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()));
                }
                else if (server.TryGetProperty("dotnetTool", out var tool) && Str(tool, "package") is { } package)
                {
                    source = "NuGet: " + package;
                }
                else if (server.TryGetProperty("archive", out var archive))
                {
                    source = L.T("package.archive", "archive") + (Str(archive, "package") ?? "");
                }

                programs.Add(source is null ? L.T("package.languageServer", "language server “{0}”", name) : L.T("package.languageServerFrom", "language server “{0}” ({1})", name, source));
            }
        }

        if (contributes.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array)
        {
            foreach (var tool in tools.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.Object))
            {
                programs.Add(L.T("package.program", "program “{0}” {1}", Str(tool, "name") ?? Str(tool, "id") ?? "?", Str(tool, "version") ?? "").TrimEnd());
            }
        }

        return programs;
    }

    /// <summary>
    /// Unpacks the package into <c>&lt;pluginsFolder&gt;\&lt;id&gt;</c>. An existing version is replaced;
    /// if it cannot be (its code is loaded), the new one waits as <c>&lt;id&gt;.pending</c> for the next start.
    /// </summary>
    public static InstallResult Install(string zipPath, string pluginsFolder, int supportedApi)
    {
        using var zip = Open(zipPath);
        var info = Inspect(zip, supportedApi, out var prefix);

        Directory.CreateDirectory(pluginsFolder);
        var staging = Path.Combine(pluginsFolder, $".staging-{Guid.NewGuid():N}");
        try
        {
            Unpack(zip, prefix, staging);
            var target = Path.Combine(pluginsFolder, info.Id);
            var pending = target + PendingSuffix;
            if (Directory.Exists(pending))
            {
                Directory.Delete(pending, recursive: true); // an earlier update that never got applied
            }

            if (!Directory.Exists(target))
            {
                Directory.Move(staging, target);
                return new InstallResult(info, target, NeedsRestart: false);
            }

            if (TryRemove(target))
            {
                Directory.Move(staging, target);
                return new InstallResult(info, target, NeedsRestart: false);
            }

            Directory.Move(staging, pending);
            return new InstallResult(info, target, NeedsRestart: true);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                TryDelete(staging);
            }
        }
    }

    /// <summary>
    /// Removes an installed plugin. True if it is gone now; false if its files are in use — then it is
    /// marked and goes away at the next start (<see cref="ApplyPending"/>).
    /// </summary>
    public static bool Uninstall(string pluginFolder)
    {
        TryDelete(pluginFolder + PendingSuffix);
        if (TryRemove(pluginFolder))
        {
            return true;
        }

        File.WriteAllText(Path.Combine(pluginFolder, RemoveMarker), "");
        return false;
    }

    /// <summary>
    /// At start, before plugins are read: finishes updates and removals that had to wait, and clears
    /// leftovers of interrupted installs.
    /// </summary>
    public static void ApplyPending(string pluginsFolder)
    {
        if (!Directory.Exists(pluginsFolder))
        {
            return;
        }

        foreach (var dir in Directory.EnumerateDirectories(pluginsFolder).ToList())
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith(".staging-", StringComparison.Ordinal) || name.StartsWith(".old-", StringComparison.Ordinal))
            {
                TryDelete(dir);
            }
            else if (name.EndsWith(PendingSuffix, StringComparison.Ordinal))
            {
                var target = dir[..^PendingSuffix.Length];
                if (!Directory.Exists(target) || TryRemove(target))
                {
                    try
                    {
                        Directory.Move(dir, target);
                    }
                    catch (IOException)
                    {
                        // Still busy (another IDE window?): try again next time.
                    }
                }
            }
            else if (File.Exists(Path.Combine(dir, RemoveMarker)))
            {
                TryRemove(dir);
            }
        }
    }

    /// <summary>True if a plugin folder is waiting to be removed (do not load it).</summary>
    public static bool IsMarkedForRemoval(string pluginFolder) => File.Exists(Path.Combine(pluginFolder, RemoveMarker));

    private static void Unpack(ZipArchive zip, string prefix, string staging)
    {
        Directory.CreateDirectory(staging);
        var root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
        foreach (var entry in zip.Entries)
        {
            var name = Normalize(entry.FullName);
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || name.Length == prefix.Length)
            {
                continue; // outside the plugin's folder in the archive (e.g. a stray README next to it)
            }

            var relative = SafeRelativePath(name[prefix.Length..]);
            var path = Path.GetFullPath(Path.Combine(staging, relative));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(L.T("package.outsideFolder", "the file “{0}” is outside the plugin folder", entry.FullName));
            }

            if (IsFolderEntry(entry))
            {
                Directory.CreateDirectory(path);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
        }
    }

    /// <summary>"plugin.json" at the root, or "name/plugin.json" when everything is inside one folder.</summary>
    private static string ManifestPrefix(List<ZipArchiveEntry> files)
    {
        var names = files.Select(e => Normalize(e.FullName)).ToList();
        if (names.Contains("plugin.json"))
        {
            return "";
        }

        var tops = names.Select(n => n.Split('/')[0]).Distinct().ToList();
        if (tops.Count == 1 && names.Contains(tops[0] + "/plugin.json"))
        {
            return tops[0] + "/";
        }

        throw new InvalidDataException(L.T("package.noManifest", "the archive has no plugin.json (it must be at the root of the archive)"));
    }

    /// <summary>A relative path inside the plugin's folder; throws for anything that could land elsewhere.</summary>
    private static string SafeRelativePath(string name)
    {
        var normalized = Normalize(name);
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (normalized.StartsWith('/') || normalized.Contains(':') || parts.Any(p => p is ".." or "."))
        {
            throw new InvalidDataException(L.T("package.badPath", "the archive has an invalid path “{0}”", name));
        }

        return Path.Combine(parts);
    }

    private static string Normalize(string name) => name.Replace('\\', '/');

    private static bool IsFolderEntry(ZipArchiveEntry entry) => entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');

    /// <summary>
    /// Moves the folder aside and deletes it. The move fails at once if a file inside is in use (a loaded
    /// assembly), so nothing is half-deleted. True if the folder is gone.
    /// </summary>
    private static bool TryRemove(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return true;
        }

        var aside = Path.Combine(Path.GetDirectoryName(folder)!, $".old-{Guid.NewGuid():N}");
        try
        {
            Directory.Move(folder, aside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        TryDelete(aside);
        return true;
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left for ApplyPending at the next start.
        }
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
