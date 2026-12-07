using System;
using System.IO;

namespace MarkdownPreview.Core;

/// <summary>Where a link or an image source of a Markdown file points on disk.</summary>
public static class LinkTarget
{
    /// <summary>
    /// The full path of a relative ("docs/a.md#part", "../img/x%20y.png") or file: link, with the
    /// "#part" and "?query" dropped; null for web addresses and other schemes, or without a folder for a relative link.
    /// </summary>
    public static string? LocalFile(string link, string? baseFolder)
    {
        if (string.IsNullOrWhiteSpace(link) || link.StartsWith('#') || link.StartsWith("//", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var path = link.Split('#', '?')[0].Trim();
            if (path.Length == 0)
            {
                return null;
            }

            if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                return Uri.TryCreate(path, UriKind.Absolute, out var fileUri) ? Path.GetFullPath(fileUri.LocalPath) : null;
            }

            // "C:\x" or "C:/x" is a path; "https:", "mailto:", "vscode:" are schemes.
            var colon = path.IndexOf(':');
            if (colon > 1 || (colon == 1 && !char.IsAsciiLetter(path[0])))
            {
                return null;
            }

            path = Uri.UnescapeDataString(path).Replace('/', Path.DirectorySeparatorChar);
            if (!Path.IsPathRooted(path))
            {
                if (baseFolder is null)
                {
                    return null;
                }

                path = Path.Combine(baseFolder, path);
            }

            return Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return null; // characters Windows does not allow in a path
        }
    }
}
