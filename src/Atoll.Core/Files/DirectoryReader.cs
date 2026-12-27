using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Atoll.Core.Files;

public sealed record FileEntry(string Name, string FullPath, bool IsDirectory);

/// <summary>Lists one directory level for the file tree: folders first, then files, ignored names skipped.</summary>
public static class DirectoryReader
{
    /// <summary>Folders hidden in the tree by default. Later this will come from settings and .gitignore.</summary>
    [PluginApi]
    public static readonly IReadOnlySet<string> IgnoredDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", "bin", "obj", "node_modules", "__pycache__", ".venv"
    };

    [PluginApi]
    public static readonly IReadOnlySet<string> IgnoredFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Thumbs.db", "Desktop.ini", ".DS_Store"
    };

    public static IReadOnlyList<FileEntry> List(string directory)
    {
        try
        {
            var info = new DirectoryInfo(directory);

            var folders = info.EnumerateDirectories()
                .Where(d => !IgnoredDirectories.Contains(d.Name))
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Select(d => new FileEntry(d.Name, d.FullName, true));

            var files = info.EnumerateFiles()
                .Where(f => !IgnoredFiles.Contains(f.Name))
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .Select(f => new FileEntry(f.Name, f.FullName, false));

            return folders.Concat(files).ToList();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            // No access or the folder disappeared: show it as empty instead of failing.
            return Array.Empty<FileEntry>();
        }
    }
}
