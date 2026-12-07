using System;
using System.Collections.Generic;
using System.Linq;
using Atoll.Sdk;

namespace GitPlugin.Core;

/// <summary>Git status as file tree marks: "M" modified, "U" not in git, "A" added, "!" conflict…</summary>
public static class GitTreeMarks
{
    public static FileDecoration For(GitChange change)
    {
        if (change.IsConflict)
        {
            return new FileDecoration(FileDecorationKind.Conflict, "!", "Конфликт слияния — нужно решить");
        }

        if (change.IsUntracked)
        {
            return new FileDecoration(FileDecorationKind.Untracked, "U", "Новый, не добавлен в git");
        }

        if (change.Index == 'D' || change.WorkTree == 'D')
        {
            return new FileDecoration(FileDecorationKind.Deleted, "D", "Удалён");
        }

        if (change.Index == 'A')
        {
            return new FileDecoration(FileDecorationKind.Added, "A", change.WorkTree == '.' ? "Добавлен в индекс" : "Добавлен в индекс, потом изменён");
        }

        if (change.Index == 'R')
        {
            return new FileDecoration(FileDecorationKind.Renamed, "R", change.OriginalPath is { } from ? $"Переименован из {from}" : "Переименован");
        }

        var where = (change.Index != '.', change.WorkTree != '.') switch
        {
            (true, true) => "изменён, часть в индексе",
            (true, false) => "изменён, в индексе",
            _ => "изменён",
        };
        return new FileDecoration(FileDecorationKind.Modified, "M", char.ToUpper(where[0]) + where[1..]);
    }

    /// <summary>Marks by full path for the tree, from the status and the ignored files and folders.</summary>
    public static Dictionary<string, FileDecoration> Build(GitStatus status, IEnumerable<string> ignored, Func<string, string> fullPath)
    {
        var result = new Dictionary<string, FileDecoration>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in ignored)
        {
            result[fullPath(path.TrimEnd('/'))] = new FileDecoration(FileDecorationKind.Ignored, "", "Игнорируется (.gitignore)");
        }

        foreach (var change in status.Changes)
        {
            result[fullPath(change.Path)] = For(change);
        }

        return result;
    }

    /// <summary>Parses <c>git ls-files --others --ignored --exclude-standard --directory -z</c>.</summary>
    public static List<string> ParseIgnored(string output) =>
        output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
}
