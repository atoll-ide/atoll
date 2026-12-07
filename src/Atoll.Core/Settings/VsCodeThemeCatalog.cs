using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Atoll.Core.Settings;

/// <summary>A color theme an installed VS Code extension (or VS Code itself) brings.</summary>
public sealed record VsCodeThemeEntry(string Label, string Path, string Source, bool IsLight);

/// <summary>
/// Finds the color themes of an installed VS Code: its built-in ones and those of the user's
/// extensions. Only reads <c>package.json</c> files; nothing is copied or installed.
/// </summary>
public static class VsCodeThemeCatalog
{
    /// <summary>
    /// Extensions whose license allows them only in Microsoft products (see CLAUDE.md): their files are
    /// not used, themes included.
    /// </summary>
    private static readonly string[] Proprietary = ["ms-dotnettools.", "ms-vscode.cpptools", "ms-vscode-remote."];

    /// <summary>Folders with extensions: the user's, then the built-in ones of each VS Code install found.</summary>
    public static List<(string Folder, string Source)> DefaultRoots()
    {
        var roots = new List<(string, string)>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        roots.Add((Path.Combine(home, ".vscode", "extensions"), ""));

        foreach (var install in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code"),
                 })
        {
            if (BuiltInExtensions(install) is { } builtIn)
            {
                roots.Add((builtIn, "VS Code"));
            }
        }

        return roots;
    }

    /// <summary>
    /// resources\app\extensions of an install. Newer VS Code keeps each version in its own folder
    /// (and an update waiting to be applied in another): the newest one is taken.
    /// </summary>
    public static string? BuiltInExtensions(string install)
    {
        try
        {
            var direct = Path.Combine(install, "resources", "app", "extensions");
            if (Directory.Exists(direct))
            {
                return direct;
            }

            if (!Directory.Exists(install))
            {
                return null;
            }

            return Directory.EnumerateDirectories(install)
                .Select(d => Path.Combine(d, "resources", "app", "extensions"))
                .Where(Directory.Exists)
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static List<VsCodeThemeEntry> Find() => Find(DefaultRoots());

    /// <param name="roots">Extension folders; <c>Source</c> names the themes ("" — the extension's own name).</param>
    public static List<VsCodeThemeEntry> Find(IEnumerable<(string Folder, string Source)> roots)
    {
        var result = new List<VsCodeThemeEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, source) in roots)
        {
            foreach (var extension in Extensions(folder))
            {
                foreach (var entry in Themes(extension, source))
                {
                    // The same theme in two places (e.g. two VS Code installs): once is enough.
                    if (seen.Add(entry.Source + "|" + entry.Label))
                    {
                        result.Add(entry);
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Extension folders, one per extension: the highest version when several are left on disk, none of
    /// those VS Code marked as removed (<c>.obsolete</c>), none of the proprietary ones.
    /// </summary>
    private static IEnumerable<string> Extensions(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var obsolete = Obsolete(folder);
        var best = new Dictionary<string, (Version Version, string Path)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(folder))
            {
                var name = Path.GetFileName(dir);
                if (obsolete.Contains(name) || Proprietary.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (ReadPackage(dir) is not { } package)
                {
                    continue;
                }

                using (package)
                {
                    var root = package.RootElement;
                    var id = $"{Str(root, "publisher")}.{Str(root, "name")}";
                    if (Proprietary.Any(p => id.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var version = Version.TryParse((Str(root, "version") ?? "").Split('-')[0], out var v) ? v : new Version(0, 0);
                    if (!best.TryGetValue(id, out var current) || version > current.Version)
                    {
                        best[id] = (version, dir);
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // An unreadable folder: whatever was found so far.
        }

        return best.Values.Select(b => b.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
    }

    private static HashSet<string> Obsolete(string folder)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var path = Path.Combine(folder, ".obsolete");
            if (File.Exists(path))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    result.Add(property.Name);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return result;
    }

    private static IEnumerable<VsCodeThemeEntry> Themes(string extension, string source)
    {
        using var package = ReadPackage(extension);
        if (package is null)
        {
            yield break;
        }

        var root = package.RootElement;
        if (!root.TryGetProperty("contributes", out var contributes) || contributes.ValueKind != JsonValueKind.Object ||
            !contributes.TryGetProperty("themes", out var themes) || themes.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        var nls = Translations(extension);
        var extensionName = Localize(Str(root, "displayName") ?? Str(root, "name") ?? Path.GetFileName(extension), nls);
        foreach (var theme in themes.EnumerateArray())
        {
            var relative = Str(theme, "path");
            if (relative is null || !relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                continue; // .tmTheme files are not supported
            }

            if (InsideExtension(extension, relative) is not { } path)
            {
                continue;
            }

            var label = Localize(Str(theme, "label") ?? Str(theme, "id") ?? Path.GetFileNameWithoutExtension(path), nls);
            var ui = Str(theme, "uiTheme") ?? "";
            yield return new VsCodeThemeEntry(label, path, source.Length > 0 ? source : extensionName,
                ui is "vs" or "hc-light");
        }
    }

    /// <summary>
    /// The full path of a theme file if it exists inside the extension's own folder; null for a path that
    /// leads outside it ("../other") or cannot be a path at all (bad characters in a hand-made package.json).
    /// </summary>
    private static string? InsideExtension(string extension, string relative)
    {
        try
        {
            var folder = Path.GetFullPath(extension).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(Path.Combine(folder, relative));
            return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static JsonDocument? ReadPackage(string extension)
    {
        try
        {
            var path = Path.Combine(extension, "package.json");
            return File.Exists(path) ? VsCodeTheme.ParseJson(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>"%darkPlusLabel%" texts of package.json are looked up in package.nls.json.</summary>
    private static Dictionary<string, string> Translations(string extension)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var path = Path.Combine(extension, "package.nls.json");
            if (!File.Exists(path))
            {
                return result;
            }

            using var document = VsCodeTheme.ParseJson(File.ReadAllText(path));
            foreach (var property in document.RootElement.EnumerateObject())
            {
                // Either "key": "text" or "key": { "message": "text", "comment": [...] }.
                var text = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString()
                    : property.Value.ValueKind == JsonValueKind.Object ? Str(property.Value, "message") : null;
                if (text is not null)
                {
                    result[property.Name] = text;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return result;
    }

    private static string Localize(string text, Dictionary<string, string> nls) =>
        text.Length > 2 && text[0] == '%' && text[^1] == '%' && nls.TryGetValue(text[1..^1], out var value) ? value : text;

    private static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
