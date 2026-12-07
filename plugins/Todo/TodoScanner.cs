using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace TodoExtension;

/// <summary>One mark found in a file. Line is zero-based.</summary>
public sealed record TodoItem(string Path, int Line, int Character, string Kind, string Text);

/// <summary>
/// Finds TODO, FIXME, HACK and XXX in the text files of a folder. Skips hidden and build folders,
/// big and binary files. Keeps the results per file, so one saved file is rescanned alone.
/// </summary>
public sealed partial class TodoScanner
{
    public const int MaxItems = 5000;
    private const long MaxFileBytes = 1 << 20;

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "dist", "build", "out", "target", "vendor", "packages", "artifacts", "__pycache__",
    };

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".ico", ".bmp", ".webp", ".pdf", ".zip", ".7z", ".gz", ".tar", ".exe", ".dll",
        ".pdb", ".so", ".dylib", ".lib", ".obj", ".o", ".a", ".class", ".jar", ".woff", ".woff2", ".ttf", ".otf",
        ".mp3", ".mp4", ".wav", ".avi", ".mov", ".db", ".sqlite", ".bin", ".nupkg",
    };

    // The mark must open a comment (//, #, /*, a "*" line of a block comment, <!--, --, ;) or the line:
    // the word inside strings and code ("TODO/FIXME" in a JSON grammar) is not a mark.
    [GeneratedRegex(@"(?:^|//+|#+|/\*+|^\s*\*+|<!--|--|;+)\s*\b(TODO|FIXME|HACK|XXX)\b[:\s(]*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Mark();

    private readonly ConcurrentDictionary<string, IReadOnlyList<TodoItem>> _byFile = new(StringComparer.OrdinalIgnoreCase);

    public string? Root { get; private set; }

    /// <summary>All marks, by file then line.</summary>
    public IReadOnlyList<TodoItem> Items =>
        _byFile.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase).SelectMany(f => f.Value).Take(MaxItems).ToList();

    public int Count => _byFile.Values.Sum(v => v.Count);

    /// <summary>Scans the whole folder again (in parallel).</summary>
    public void ScanAll(string? root)
    {
        Root = root;
        _byFile.Clear();
        if (root is null || !Directory.Exists(root))
        {
            return;
        }

        Parallel.ForEach(Files(root), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, ScanFile);
    }

    /// <summary>A file was saved: only it is read again. False if it is not in the folder.</summary>
    public bool Rescan(string path)
    {
        if (Root is null || !IsUnder(path, Root))
        {
            return false;
        }

        _byFile.TryRemove(path, out _);
        if (File.Exists(path) && !IsSkipped(path, Root))
        {
            ScanFile(path);
        }

        return true;
    }

    private void ScanFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxFileBytes || BinaryExtensions.Contains(info.Extension))
            {
                return;
            }

            var found = new List<TodoItem>();
            var line = 0;
            foreach (var text in File.ReadLines(path))
            {
                if (text.IndexOf('\0') >= 0)
                {
                    return; // binary after all
                }

                if (Mark().Match(text) is { Success: true } match)
                {
                    found.Add(new TodoItem(path, line, match.Groups[1].Index, match.Groups[1].Value, match.Groups[2].Value.Trim().TrimEnd('*', '/', '-', '>', ' ')));
                }

                line++;
            }

            if (found.Count > 0)
            {
                _byFile[path] = found;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // locked or gone: skipped
        }
    }

    private static IEnumerable<string> Files(string root)
    {
        var folders = new Stack<string>();
        folders.Push(root);
        while (folders.Count > 0)
        {
            var folder = folders.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(folder).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                var name = Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    if (!name.StartsWith('.') && !SkippedFolders.Contains(name))
                    {
                        folders.Push(entry);
                    }
                }
                else
                {
                    yield return entry;
                }
            }
        }
    }

    private static bool IsUnder(string path, string root) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static bool IsSkipped(string path, string root)
    {
        var relative = Path.GetRelativePath(root, Path.GetDirectoryName(path)!);
        return relative != "." && relative.Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.') || SkippedFolders.Contains(part));
    }
}
