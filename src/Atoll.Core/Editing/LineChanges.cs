using System.Collections.Generic;

namespace Atoll.Core.Editing;

[PluginApi]
public enum LineChangeKind
{
    /// <summary>New lines.</summary>
    Added,

    /// <summary>Lines that replace others.</summary>
    Modified,

    /// <summary>Lines were removed just above <see cref="LineChange.StartLine"/> (a mark between lines).</summary>
    Deleted,
}

/// <summary>A run of changed lines in the current text, 0-based; a deletion has no lines of its own.</summary>
[PluginApi]
public readonly record struct LineChange(int StartLine, int LineCount, LineChangeKind Kind);

/// <summary>What the gutter shows next to a file compared with its committed version.</summary>
[PluginApi]
public static class LineChanges
{
    /// <summary>
    /// Changed runs of the new text from a line diff: removed lines followed by added ones are
    /// "modified" (as many as were added; extra added ones are "added"), added alone are "added",
    /// removed alone are a "deleted" mark at the line that follows them.
    /// </summary>
    public static List<LineChange> FromDiff(IReadOnlyList<LineDiff.Line> diff)
    {
        var result = new List<LineChange>();
        var newLine = 0; // 0-based line in the new text where the next new line goes
        var i = 0;
        while (i < diff.Count)
        {
            if (diff[i].Kind == LineDiff.Kind.Same)
            {
                newLine++;
                i++;
                continue;
            }

            var removed = 0;
            var added = 0;
            while (i < diff.Count && diff[i].Kind != LineDiff.Kind.Same)
            {
                if (diff[i].Kind == LineDiff.Kind.Removed)
                {
                    removed++;
                }
                else
                {
                    added++;
                }

                i++;
            }

            if (added == 0)
            {
                result.Add(new LineChange(newLine, 0, LineChangeKind.Deleted));
                continue;
            }

            var modified = System.Math.Min(removed, added);
            if (modified > 0)
            {
                result.Add(new LineChange(newLine, modified, LineChangeKind.Modified));
            }

            if (added > modified)
            {
                result.Add(new LineChange(newLine + modified, added - modified, LineChangeKind.Added));
            }

            newLine += added;
        }

        return result;
    }

    /// <summary>Compares the committed text with the current one; null when they differ too much to say.</summary>
    public static List<LineChange>? Compare(string committed, string current, int maxEdits = 2000)
    {
        var diff = LineDiff.Compare(LineDiff.SplitLines(committed), LineDiff.SplitLines(current), maxEdits);
        return diff is null ? null : FromDiff(diff);
    }
}
