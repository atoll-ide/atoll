using System;
using System.IO;
using System.Text;

namespace Atoll.Core.Plugins;

/// <summary>
/// README.md of a plugin: what the plugins page shows about it. It lies in the plugin's folder and goes to the
/// catalog too, so it can be read before the plugin is installed; a language pack may bring a translation
/// (<c>readme/&lt;id&gt;.md</c>, see <see cref="Localization.Catalog.Readme"/>).
/// </summary>
public static class PluginReadme
{
    public const string FileName = "README.md";

    /// <summary>Longer ones are cut: this is a page about a plugin, not a manual.</summary>
    public const int MaxLength = 32 * 1024;

    /// <summary>The text for the page: without the title, which the page has already; null if there is nothing to show.</summary>
    public static string? Prepare(string? markdown)
    {
        if (markdown is null)
        {
            return null;
        }

        var text = (markdown.Length > MaxLength ? markdown[..MaxLength] : markdown).TrimStart('﻿', ' ', '\r', '\n', '\t');
        if (text.StartsWith("# ", StringComparison.Ordinal))
        {
            var end = text.IndexOf('\n');
            text = end < 0 ? "" : text[(end + 1)..];
        }

        return text.Trim() is { Length: > 0 } body ? body : null;
    }

    /// <summary>README.md of an installed plugin; null without one.</summary>
    public static string? Read(string folder) => ReadFile(Path.Combine(folder, FileName));

    internal static string? ReadFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var reader = new StreamReader(path, Encoding.UTF8);
            var buffer = new char[MaxLength];
            return Prepare(new string(buffer, 0, reader.ReadBlock(buffer)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
