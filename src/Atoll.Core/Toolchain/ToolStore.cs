using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atoll.Core.Localization;

namespace Atoll.Core.Toolchain;

/// <summary>A tool the IDE installed: its folder, program, PATH folders and variables (all full paths).</summary>
public sealed record InstalledTool(
    string Id,
    string Name,
    string Version,
    string Folder,
    string Executable,
    IReadOnlyList<string> PathFolders,
    IReadOnlyDictionary<string, string> Env)
{
    /// <summary>Arguments to run <see cref="Executable"/> with before the folder is deleted (see <see cref="ToolDefinition.BeforeRemove"/>).</summary>
    public IReadOnlyList<string> BeforeRemove { get; init; } = Array.Empty<string>();
}

/// <summary>
/// The IDE's own copies of tools: %APPDATA%\Atoll\tools\&lt;id&gt;@&lt;version&gt;. Each folder holds a stamp
/// (atoll-tool.json) written after a complete install: what the tool puts on PATH and in the environment.
/// The stamp is all the IDE reads at start, so a tool keeps working when the plugin that asked for it is
/// turned off — the user installed it and removes it on the "Инструменты" page.
/// </summary>
public sealed class ToolStore
{
    public const string StampFile = "atoll-tool.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public ToolStore(string folder) => Folder = folder;

    /// <summary>%APPDATA%\Atoll\tools (or the test profile's tools folder).</summary>
    public static string DefaultFolder => Path.Combine(Settings.SettingsStore.Folder, "tools");

    public string Folder { get; }

    public string FolderOf(ToolDefinition definition) => Path.Combine(Folder, definition.Key);

    /// <summary>The installed copy of exactly this version, or null.</summary>
    public InstalledTool? Find(ToolDefinition definition) => Read(FolderOf(definition));

    public bool IsInstalled(ToolDefinition definition) => Find(definition) is not null;

    /// <summary>
    /// The copy to show for a description: exactly its version, else the newest installed version of the
    /// same tool (a release channel's "10.0" is installed as "10.0.404").
    /// </summary>
    public InstalledTool? FindAny(ToolDefinition definition) =>
        Find(definition) ?? Installed().FirstOrDefault(t => string.Equals(t.Id, definition.Id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The newest installed version of every tool, by id. Broken or half-installed folders are skipped.</summary>
    public IReadOnlyList<InstalledTool> Installed()
    {
        if (!Directory.Exists(Folder))
        {
            return Array.Empty<InstalledTool>();
        }

        IEnumerable<string> folders;
        try
        {
            folders = Directory.GetDirectories(Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<InstalledTool>();
        }

        return folders
            .Select(Read)
            .OfType<InstalledTool>()
            .GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(t => t.Version, VersionComparer.Instance).First())
            .OrderBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Records a finished install: the program must be there.</summary>
    public void WriteStamp(ToolDefinition definition)
    {
        var stamp = new Stamp
        {
            Id = definition.Id,
            Name = definition.Name.Length > 0 ? definition.Name : definition.Id,
            Version = definition.Version,
            Executable = definition.Executable,
            Path = definition.Path.Count > 0 ? definition.Path : new List<string> { ParentOf(definition.Executable) },
            Env = new Dictionary<string, string>(definition.Env, StringComparer.OrdinalIgnoreCase),
            BeforeRemove = definition.BeforeRemove.ToList(),
        };
        File.WriteAllText(Path.Combine(FolderOf(definition), StampFile), JsonSerializer.Serialize(stamp, JsonOptions));
    }

    /// <summary>
    /// Brings the stamp of an installed tool in step with its plugin's description of the same version: the
    /// variables it sets for the IDE's processes may change with the plugin (lang-php dropped PHPRC — it made every
    /// other PHP read the IDE's php.ini). True when the stamp was rewritten.
    /// </summary>
    public bool Refresh(ToolDefinition definition)
    {
        var folder = FolderOf(definition);
        if (Read(folder) is not { } installed || !string.Equals(installed.Version, definition.Version, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var root = Path.GetFullPath(folder);
        var wanted = definition.Env
            .Where(e => e.Key.Length > 0 && !e.Key.Contains('=') && !string.Equals(e.Key, "PATH", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(e => e.Key, e => e.Value.Replace("${toolDir}", root, StringComparison.Ordinal), StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == installed.Env.Count && wanted.All(e => installed.Env.TryGetValue(e.Key, out var v) && v == e.Value))
        {
            return false;
        }

        try
        {
            WriteStamp(definition);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Deletes an installed version. Returns an error (files in use), or null.</summary>
    public string? Remove(string id, string version)
    {
        if (!ToolDefinition.IsSafeName(id) || !ToolDefinition.IsSafeName(version))
        {
            return L.T("toolStore.badName", "invalid program name");
        }

        var folder = Path.Combine(Folder, $"{id}@{version}");
        try
        {
            if (!Directory.Exists(folder))
            {
                return null;
            }

            // The stamp goes first: a folder that could only be deleted half-way no longer counts as installed.
            var stamp = Path.Combine(folder, StampFile);
            if (File.Exists(stamp))
            {
                File.Delete(stamp);
            }

            Directory.Delete(folder, recursive: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return L.T("toolStore.inUse", "the program's files are in use (is it running now?):") + ex.Message;
        }
    }

    /// <summary>The stamp of a folder as an installed tool, or null when it is missing, broken or points outside the folder.</summary>
    public static InstalledTool? Read(string folder)
    {
        try
        {
            var path = Path.Combine(folder, StampFile);
            if (!File.Exists(path))
            {
                return null;
            }

            var stamp = ParseStamp(File.ReadAllText(path));
            if (stamp is null || !ToolDefinition.IsSafeName(stamp.Id) || !ToolDefinition.IsSafeName(stamp.Version)
                || !ToolDefinition.IsRelative(stamp.Executable))
            {
                return null;
            }

            var root = Path.GetFullPath(folder);
            var executable = Inside(root, stamp.Executable);
            if (executable is null || !File.Exists(executable))
            {
                return null;
            }

            var pathFolders = stamp.Path
                .Select(p => p is "" or "." ? root : ToolDefinition.IsRelative(p) ? Inside(root, p) : null)
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var env = stamp.Env
                .Where(e => e.Key.Length > 0 && !e.Key.Contains('=') && !string.Equals(e.Key, "PATH", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(e => e.Key, e => e.Value.Replace("${toolDir}", root, StringComparison.Ordinal), StringComparer.OrdinalIgnoreCase);
            return new InstalledTool(stamp.Id, stamp.Name.Length > 0 ? stamp.Name : stamp.Id, stamp.Version, root, executable, pathFolders, env)
            {
                BeforeRemove = stamp.BeforeRemove,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads a stamp by hand: this runs before the window opens, and a typed deserializer costs
    /// about 15 ms there (building its metadata) against under 3 ms for JsonDocument.
    /// </summary>
    private static Stamp? ParseStamp(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var stamp = new Stamp();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            var value = property.Value;
            switch (property.Name.ToLowerInvariant())
            {
                case "id" when value.ValueKind == JsonValueKind.String:
                    stamp.Id = value.GetString()!;
                    break;
                case "name" when value.ValueKind == JsonValueKind.String:
                    stamp.Name = value.GetString()!;
                    break;
                case "version" when value.ValueKind == JsonValueKind.String:
                    stamp.Version = value.GetString()!;
                    break;
                case "executable" when value.ValueKind == JsonValueKind.String:
                    stamp.Executable = value.GetString()!;
                    break;
                case "path" when value.ValueKind == JsonValueKind.Array:
                    stamp.Path = value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
                    break;
                case "beforeremove" when value.ValueKind == JsonValueKind.Array:
                    stamp.BeforeRemove = value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
                    break;
                case "env" when value.ValueKind == JsonValueKind.Object:
                    foreach (var variable in value.EnumerateObject().Where(v => v.Value.ValueKind == JsonValueKind.String))
                    {
                        stamp.Env[variable.Name] = variable.Value.GetString()!;
                    }

                    break;
            }
        }

        return stamp;
    }

    private static string ParentOf(string relative)
    {
        var normalized = relative.Replace('\\', '/');
        var slash = normalized.LastIndexOf('/');
        return slash < 0 ? "." : normalized[..slash];
    }

    private static string? Inside(string root, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(root, relative));
        return full.Equals(root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? full.TrimEnd(Path.DirectorySeparatorChar)
            : null;
    }

    private sealed class Stamp
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Version { get; set; } = "";
        public string Executable { get; set; } = "";
        public List<string> Path { get; set; } = new();
        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)] // keeps the case-insensitive dictionary
        public Dictionary<string, string> Env { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> BeforeRemove { get; set; } = new();
    }
}

/// <summary>
/// Compares versions like "8.4.14", "3.13.0rc1", "v22.11.0" by their numeric parts; a version with
/// more parts is newer when the rest is equal ("1.2.1" &gt; "1.2"). Text after the numbers is ignored.
/// </summary>
public sealed class VersionComparer : IComparer<string>
{
    public static VersionComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        var a = Parts(x);
        var b = Parts(y);
        for (var i = 0; i < Math.Max(a.Count, b.Count); i++)
        {
            var left = i < a.Count ? a[i] : -1;
            var right = i < b.Count ? b[i] : -1;
            if (left != right)
            {
                return left.CompareTo(right);
            }
        }

        return 0;
    }

    /// <summary><paramref name="version"/> is <paramref name="minimum"/> or newer; any version when there is no minimum.</summary>
    public static bool IsAtLeast(string? version, string? minimum) =>
        string.IsNullOrWhiteSpace(minimum) || (version is not null && Instance.Compare(version, minimum) >= 0);

    private static List<long> Parts(string? version)
    {
        var parts = new List<long>();
        if (version is null)
        {
            return parts;
        }

        var text = version.Trim().TrimStart('v', 'V');
        var i = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            var start = i;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
            }

            parts.Add(long.TryParse(text.AsSpan(start, Math.Min(i - start, 18)), out var value) ? value : long.MaxValue);
            if (i < text.Length && text[i] == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))
            {
                i++;
                continue;
            }

            break;
        }

        return parts;
    }
}
