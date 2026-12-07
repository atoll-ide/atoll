using System;
using System.Collections.Generic;
using System.IO;
using Atoll.Core.Localization;

namespace Atoll.Sdk;

/// <summary>
/// All marks of all providers, ready for the tree: a file's own mark (the stronger one if two
/// providers mark it), a folder's mark (the strongest of what is inside it, never "ignored" from
/// inside), and dimming for everything under an ignored folder.
/// </summary>
public sealed class FileDecorationMap
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly Dictionary<string, FileDecoration> _files = new(PathComparer);
    private readonly Dictionary<string, FileDecorationKind> _folders = new(PathComparer);
    private readonly HashSet<string> _ignored = new(PathComparer);

    public static FileDecorationMap Empty { get; } = new([]);

    public FileDecorationMap(IEnumerable<IReadOnlyDictionary<string, FileDecoration>> sources)
    {
        foreach (var source in sources)
        {
            foreach (var (path, decoration) in source)
            {
                var key = Normalize(path);
                if (decoration.Kind == FileDecorationKind.Ignored)
                {
                    _ignored.Add(key);
                    continue;
                }

                if (!_files.TryGetValue(key, out var old) || Rank(decoration.Kind) > Rank(old.Kind))
                {
                    _files[key] = decoration;
                }

                for (var folder = Path.GetDirectoryName(key); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
                {
                    if (_folders.TryGetValue(folder, out var kind) && Rank(kind) >= Rank(decoration.Kind))
                    {
                        break; // this folder and everything above it already show something at least as strong
                    }

                    _folders[folder] = decoration.Kind;
                }
            }
        }
    }

    public bool IsEmpty => _files.Count == 0 && _ignored.Count == 0;

    /// <summary>The mark of a file, or "ignored" if it or a folder above it is ignored, or null.</summary>
    public FileDecoration? ForFile(string fullPath)
    {
        var key = Normalize(fullPath);
        if (_files.TryGetValue(key, out var decoration))
        {
            return decoration;
        }

        return IsIgnored(key) ? IgnoredMark : null;
    }

    /// <summary>The strongest mark inside a folder; "ignored" for an ignored folder; null if nothing.</summary>
    public FileDecorationKind? ForFolder(string fullPath)
    {
        var key = Normalize(fullPath);
        if (IsIgnored(key))
        {
            return FileDecorationKind.Ignored;
        }

        return _folders.TryGetValue(key, out var kind) ? kind : null;
    }

    private static readonly FileDecoration IgnoredMark = new(FileDecorationKind.Ignored, "", L.T("tree.untracked", "Not tracked (ignored)"));

    private bool IsIgnored(string key)
    {
        if (_ignored.Count == 0)
        {
            return false;
        }

        for (var path = key; !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
        {
            if (_ignored.Contains(path))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Which mark wins when a file has two, and what a folder shows.</summary>
    public static int Rank(FileDecorationKind kind) => kind switch
    {
        FileDecorationKind.Conflict => 6,
        FileDecorationKind.Modified => 5,
        FileDecorationKind.Deleted => 4,
        FileDecorationKind.Renamed => 3,
        FileDecorationKind.Added => 2,
        FileDecorationKind.Untracked => 1,
        _ => 0,
    };

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));
}
