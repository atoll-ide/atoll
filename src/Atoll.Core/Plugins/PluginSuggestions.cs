using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Atoll.Core.Languages;

namespace Atoll.Core.Plugins;

/// <summary>A plugin that is installed but turned off, with the languages it would bring.</summary>
public sealed record InstalledPlugin(string Id, string Name, PluginContributions? Contributions);

/// <summary>What to offer for an opened file: turn on an installed plugin, or install one from the catalog.</summary>
public sealed record PluginSuggestion(string PluginId, string Name, string Description, bool IsInstalled, CatalogEntry? Entry);

/// <summary>
/// Which plugin to offer when a file no enabled plugin understands is opened: first one that is installed
/// but turned off (no download), then one from the catalog that is not installed. Pure logic, no UI.
/// </summary>
public static class PluginSuggestions
{
    /// <summary>The key the file is matched by: ".php", or the whole lower-case name for files without an extension ("dockerfile").</summary>
    public static string KeyOf(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        var ext = ExtensionOf(name);
        return ext.Length > 1 ? ext : name;
    }

    /// <summary>".php" for "index.php"; empty for "Dockerfile" and for dot-files like ".gitignore".</summary>
    private static string ExtensionOf(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[dot..] : "";
    }

    public static PluginSuggestion? Find(
        string path,
        IEnumerable<InstalledPlugin> disabled,
        IEnumerable<CatalogEntry> catalog,
        ICollection<string> installedIds,
        ICollection<string> dismissedIds)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        var ext = ExtensionOf(name);
        if (name.Length == 0)
        {
            return null;
        }

        foreach (var plugin in disabled)
        {
            if (dismissedIds.Contains(plugin.Id) || plugin.Contributions is null)
            {
                continue;
            }

            var language = plugin.Contributions.Languages.FirstOrDefault(l =>
                l.Filenames.Any(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase))
                || (ext.Length > 1 && l.Extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase))));
            if (language is not null)
            {
                return new PluginSuggestion(plugin.Id, plugin.Name, "", IsInstalled: true, Entry: null);
            }
        }

        foreach (var entry in catalog)
        {
            if (installedIds.Contains(entry.Id) || dismissedIds.Contains(entry.Id))
            {
                continue;
            }

            if (entry.Extensions.Contains(name) || (ext.Length > 1 && entry.Extensions.Contains(ext)))
            {
                return new PluginSuggestion(entry.Id, entry.Name, entry.Description, IsInstalled: false, entry);
            }
        }

        return null;
    }

    /// <summary>
    /// The plugin whose debugger starts files of <paramref name="languageId"/>, for F5 on a file no enabled plugin can
    /// debug or run (a page: the JavaScript plugin debugs it in a browser). The user asked by pressing F5, so earlier
    /// "don't suggest" answers do not count.
    /// </summary>
    public static PluginSuggestion? FindDebugger(string languageId, IEnumerable<InstalledPlugin> disabled,
        IEnumerable<CatalogEntry> catalog, ICollection<string> installedIds)
    {
        if (disabled.FirstOrDefault(p => p.Contributions?.Debuggers.Any(d => d.Debugs(languageId)) == true) is { } plugin)
        {
            return new PluginSuggestion(plugin.Id, plugin.Name, "", IsInstalled: true, Entry: null);
        }

        return catalog.FirstOrDefault(e => !installedIds.Contains(e.Id) && e.Debugs.Contains(languageId, StringComparer.OrdinalIgnoreCase)) is { } entry
            ? new PluginSuggestion(entry.Id, entry.Name, entry.Description, IsInstalled: false, entry)
            : null;
    }
}
