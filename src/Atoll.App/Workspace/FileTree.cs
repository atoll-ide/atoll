using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Atoll.Core.Files;

namespace Atoll.App.Workspace;

/// <summary>Flat, lazily loaded file tree: children are read from disk only when a folder is expanded.</summary>
public sealed class FileTree
{
    public ObservableCollection<FileTreeRow> Rows { get; } = new();

    public string? RootPath { get; private set; }

    public void Open(string rootPath)
    {
        RootPath = rootPath;
        Rows.Clear();
        foreach (var entry in DirectoryReader.List(rootPath))
        {
            Rows.Add(new FileTreeRow(entry.Name, entry.FullPath, entry.IsDirectory, 0));
        }
    }

    /// <summary>
    /// Re-reads the root and every expanded folder and applies the difference: rows of files that are
    /// still there stay the same objects (selection, marks and scroll position survive), expanded folders
    /// stay expanded, new files appear, deleted ones go away with their subtrees.
    /// </summary>
    public void Refresh()
    {
        if (RootPath is not { } root)
        {
            return;
        }

        var existing = new Dictionary<string, FileTreeRow>(StringComparer.Ordinal);
        foreach (var row in Rows)
        {
            existing[Key(row.FullPath, row.IsDirectory)] = row;
        }

        var target = new List<FileTreeRow>(Rows.Count);
        AddLevel(root, 0);
        ListSync.Apply(Rows, target);

        void AddLevel(string directory, int depth)
        {
            foreach (var entry in DirectoryReader.List(directory))
            {
                if (!existing.TryGetValue(Key(entry.FullPath, entry.IsDirectory), out var row) || row.Depth != depth)
                {
                    row = new FileTreeRow(entry.Name, entry.FullPath, entry.IsDirectory, depth);
                }

                target.Add(row);
                if (row.IsExpanded)
                {
                    AddLevel(row.FullPath, depth + 1);
                }
            }
        }
    }

    // Ordinal: a rename that only changes the letter case gives a new row with the new name.
    private static string Key(string path, bool isDirectory) => (isDirectory ? "d|" : "f|") + path;

    /// <summary>
    /// Expands the folders down to <paramref name="path"/> and returns its row ("Показать в дереве"); null
    /// when the file is outside the open folder or hidden in the tree.
    /// </summary>
    public FileTreeRow? Reveal(string path)
    {
        if (RootPath is null)
        {
            return null;
        }

        var relative = System.IO.Path.GetRelativePath(RootPath, path);
        if (relative.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(relative))
        {
            return null;
        }

        FileTreeRow? row = null;
        var current = RootPath;
        foreach (var part in relative.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar))
        {
            if (row is { IsDirectory: true })
            {
                Expand(row);
            }

            current = System.IO.Path.Combine(current, part);
            row = null;
            foreach (var candidate in Rows)
            {
                if (string.Equals(candidate.FullPath, current, StringComparison.OrdinalIgnoreCase))
                {
                    row = candidate;
                    break;
                }
            }

            if (row is null)
            {
                return null;
            }
        }

        return row;
    }

    /// <summary>The folder a row is in; null at the top.</summary>
    public FileTreeRow? Parent(FileTreeRow row)
    {
        for (var i = Rows.IndexOf(row) - 1; i >= 0; i--)
        {
            if (Rows[i].Depth < row.Depth)
            {
                return Rows[i];
            }
        }

        return null;
    }

    /// <summary>The first row inside an open folder; null when it is empty.</summary>
    public FileTreeRow? FirstChild(FileTreeRow row) =>
        Rows.IndexOf(row) is >= 0 and var i && i + 1 < Rows.Count && Rows[i + 1].Depth > row.Depth ? Rows[i + 1] : null;

    public void Toggle(FileTreeRow row)
    {
        if (!row.IsDirectory)
        {
            return;
        }

        if (row.IsExpanded)
        {
            Collapse(row);
        }
        else
        {
            Expand(row);
        }
    }

    public void Expand(FileTreeRow row)
    {
        if (!row.IsDirectory || row.IsExpanded)
        {
            return;
        }

        var index = Rows.IndexOf(row);
        if (index < 0)
        {
            return;
        }

        var insertAt = index + 1;
        foreach (var entry in DirectoryReader.List(row.FullPath))
        {
            Rows.Insert(insertAt++, new FileTreeRow(entry.Name, entry.FullPath, entry.IsDirectory, row.Depth + 1));
        }

        row.IsExpanded = true;
    }

    public void Collapse(FileTreeRow row)
    {
        if (!row.IsDirectory || !row.IsExpanded)
        {
            return;
        }

        var index = Rows.IndexOf(row);
        if (index < 0)
        {
            return;
        }

        // Remove every row below that is deeper than this folder (its whole subtree).
        while (index + 1 < Rows.Count && Rows[index + 1].Depth > row.Depth)
        {
            Rows.RemoveAt(index + 1);
        }

        row.IsExpanded = false;
    }
}
