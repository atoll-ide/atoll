using System;
using System.Collections.Generic;
using System.Linq;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace GitPlugin.Core;

/// <summary>Git status as file tree marks: "M" modified, "U" not in git, "A" added, "!" conflict…</summary>
public static class GitTreeMarks
{
    public static FileDecoration For(GitChange change)
    {
        if (change.IsConflict)
        {
            return new FileDecoration(FileDecorationKind.Conflict, "!", L.T("git.mark.conflict", "Merge conflict — needs resolving"));
        }

        if (change.IsUntracked)
        {
            return new FileDecoration(FileDecorationKind.Untracked, "U", L.T("git.mark.untracked", "New, not added to git"));
        }

        if (change.Index == 'D' || change.WorkTree == 'D')
        {
            return new FileDecoration(FileDecorationKind.Deleted, "D", L.T("git.mark.deleted", "Deleted"));
        }

        if (change.Index == 'A')
        {
            return new FileDecoration(FileDecorationKind.Added, "A", change.WorkTree == '.' ? L.T("git.mark.added", "Staged") : L.T("git.mark.addedChanged", "Staged, then changed"));
        }

        if (change.Index == 'R')
        {
            return new FileDecoration(FileDecorationKind.Renamed, "R", change.OriginalPath is { } from ? L.T("git.mark.renamedFrom", "Renamed from {0}", from) : L.T("git.mark.renamed", "Renamed"));
        }

        var where = (change.Index != '.', change.WorkTree != '.') switch
        {
            (true, true) => L.T("git.mark.modifiedPartly", "changed, partly staged"),
            (true, false) => L.T("git.mark.modifiedStaged", "changed, staged"),
            _ => L.T("git.mark.modified", "changed"),
        };
        return new FileDecoration(FileDecorationKind.Modified, "M", char.ToUpper(where[0]) + where[1..]);
    }

    /// <summary>Marks by full path for the tree, from the status and the ignored files and folders.</summary>
    public static Dictionary<string, FileDecoration> Build(GitStatus status, IEnumerable<string> ignored, Func<string, string> fullPath)
    {
        var result = new Dictionary<string, FileDecoration>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in ignored)
        {
            result[fullPath(path.TrimEnd('/'))] = new FileDecoration(FileDecorationKind.Ignored, "", L.T("git.mark.ignored", "Ignored (.gitignore)"));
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
