using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WordPressPlugin.Core;

/// <summary>What kind of WordPress folder is open.</summary>
public enum WordPressKind
{
    /// <summary>A whole site: WordPress itself is in the folder (or the folder is inside one).</summary>
    Site,

    /// <summary>A site's wp-content without WordPress itself (a common repository layout).</summary>
    Content,

    /// <summary>One theme: style.css with "Theme Name:".</summary>
    Theme,

    /// <summary>One plugin: a PHP file with "Plugin Name:" in its header.</summary>
    Plugin,
}

/// <summary>
/// A WordPress folder: what it is and where WordPress itself is (for WP-CLI's --path). Found by files
/// WordPress always has, so an ordinary PHP project is not taken for one.
/// </summary>
public sealed record WordPressProject(WordPressKind Kind, string Folder, string? SiteRoot, string? Name)
{
    /// <summary>Folders a site is often kept in inside a repository.</summary>
    private static readonly string[] SiteSubfolders = ["public", "public_html", "www", "htdocs", "web", "wordpress", "wp", "site"];

    /// <summary>The WordPress folder <paramref name="folder"/> is, or null for anything else.</summary>
    public static WordPressProject? Detect(string? folder)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return null;
        }

        folder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (FindSiteRoot(folder) is { } root)
        {
            // Inside a site, a theme or a plugin folder is still that theme or plugin, with WP-CLI for the site.
            var own = ThemeName(folder) is { } theme ? new WordPressProject(WordPressKind.Theme, folder, root, theme)
                : PluginName(folder) is { } plugin ? new WordPressProject(WordPressKind.Plugin, folder, root, plugin)
                : null;
            return own ?? new WordPressProject(WordPressKind.Site, folder, root, null);
        }

        if (ThemeName(folder) is { } themeName)
        {
            return new WordPressProject(WordPressKind.Theme, folder, null, themeName);
        }

        if (PluginName(folder) is { } pluginName)
        {
            return new WordPressProject(WordPressKind.Plugin, folder, null, pluginName);
        }

        var content = Path.GetFileName(folder).Equals("wp-content", StringComparison.OrdinalIgnoreCase) ? folder : Path.Combine(folder, "wp-content");
        if (Directory.Exists(Path.Combine(content, "themes")) || Directory.Exists(Path.Combine(content, "plugins")))
        {
            return new WordPressProject(WordPressKind.Content, folder, null, null);
        }

        return null;
    }

    /// <summary>WordPress itself: the folder, one above it (up to 5), or a usual subfolder ("public"…).</summary>
    public static string? FindSiteRoot(string folder)
    {
        var current = new DirectoryInfo(folder);
        for (var i = 0; i < 6 && current is not null; i++, current = current.Parent)
        {
            if (IsSiteRoot(current.FullName))
            {
                return current.FullName;
            }
        }

        return SiteSubfolders.Select(s => Path.Combine(folder, s)).FirstOrDefault(IsSiteRoot);
    }

    /// <summary>wp-load.php next to wp-includes: WordPress itself, not just a file named like it.</summary>
    public static bool IsSiteRoot(string folder) =>
        File.Exists(Path.Combine(folder, "wp-load.php")) && Directory.Exists(Path.Combine(folder, "wp-includes"));

    /// <summary>The theme's name from style.css, or null when the folder is not a theme.</summary>
    public static string? ThemeName(string folder) => HeaderField(Path.Combine(folder, "style.css"), "Theme Name");

    /// <summary>The plugin's name from the header of one of its top PHP files, or null.</summary>
    public static string? PluginName(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*.php").Take(30).Select(f => HeaderField(f, "Plugin Name")).FirstOrDefault(n => n is not null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>"Theme Name: Twenty Twenty-Six" in the first 8 KB, the way WordPress reads headers.</summary>
    public static string? HeaderField(string file, string field)
    {
        try
        {
            if (!File.Exists(file))
            {
                return null;
            }

            using var stream = File.OpenRead(file);
            var buffer = new byte[8192];
            var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            var text = Encoding.UTF8.GetString(buffer, 0, read);
            var match = System.Text.RegularExpressions.Regex.Match(text,
                @"^[ \t/*#@]*" + System.Text.RegularExpressions.Regex.Escape(field) + @":(.*)$",
                System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var value = match.Success ? match.Groups[1].Value.Replace("*/", "").Trim() : "";
            return value.Length > 0 ? value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
