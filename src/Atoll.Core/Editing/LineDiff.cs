using System;
using System.Collections.Generic;
using System.Text;

namespace Atoll.Core.Editing;

/// <summary>
/// Line-by-line comparison of two texts (Myers' algorithm, as in git) and a unified diff of it.
/// Line endings do not count: "a\r\n" and "a\n" are the same line.
/// </summary>
[PluginApi]
public static class LineDiff
{
    public enum Kind
    {
        Same,
        Removed,
        Added,
    }

    /// <param name="OldNumber">1-based line in the old text, 0 for an added line.</param>
    /// <param name="NewNumber">1-based line in the new text, 0 for a removed line.</param>
    public readonly record struct Line(Kind Kind, string Text, int OldNumber, int NewNumber);

    /// <summary>Lines without their endings; a final line break does not make an empty last line.</summary>
    public static string[] SplitLines(string text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    /// <summary>
    /// The lines of both texts with what happened to each. Null when the texts differ in more than
    /// <paramref name="maxEdits"/> lines: the comparison would take too long and say little anyway.
    /// </summary>
    public static List<Line>? Compare(IReadOnlyList<string> oldLines, IReadOnlyList<string> newLines, int maxEdits = 2000)
    {
        // Common start and end first: usually most of a file, and cheap.
        var prefix = 0;
        while (prefix < oldLines.Count && prefix < newLines.Count && oldLines[prefix] == newLines[prefix])
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < oldLines.Count - prefix && suffix < newLines.Count - prefix
               && oldLines[oldLines.Count - 1 - suffix] == newLines[newLines.Count - 1 - suffix])
        {
            suffix++;
        }

        var middle = Myers(oldLines, newLines, prefix, oldLines.Count - prefix - suffix, newLines.Count - prefix - suffix, maxEdits);
        if (middle is null)
        {
            return null;
        }

        var result = new List<Line>(oldLines.Count + newLines.Count);
        for (var i = 0; i < prefix; i++)
        {
            result.Add(new Line(Kind.Same, oldLines[i], i + 1, i + 1));
        }

        int oldNumber = prefix, newNumber = prefix;
        foreach (var (kind, text) in middle)
        {
            switch (kind)
            {
                case Kind.Same:
                    result.Add(new Line(kind, text, ++oldNumber, ++newNumber));
                    break;
                case Kind.Removed:
                    result.Add(new Line(kind, text, ++oldNumber, 0));
                    break;
                default:
                    result.Add(new Line(kind, text, 0, ++newNumber));
                    break;
            }
        }

        for (var i = 0; i < suffix; i++)
        {
            result.Add(new Line(Kind.Same, oldLines[oldLines.Count - suffix + i], ++oldNumber, ++newNumber));
        }

        return result;
    }

    /// <summary>
    /// Unified diff ("--- old", "+++ new", "@@ -a,b +c,d @@", lines with " ", "-", "+"), as git shows it.
    /// Empty when nothing differs.
    /// </summary>
    public static string Unified(IReadOnlyList<Line> lines, string oldName, string newName, int context = 3)
    {
        var text = new StringBuilder();
        var i = 0;
        while (i < lines.Count)
        {
            while (i < lines.Count && lines[i].Kind == Kind.Same)
            {
                i++;
            }

            if (i == lines.Count)
            {
                break;
            }

            // A hunk: from a change, joined with the next ones closer than 2 × context.
            var start = Math.Max(0, i - context);
            var end = i;
            while (true)
            {
                while (end < lines.Count && lines[end].Kind != Kind.Same)
                {
                    end++;
                }

                var next = end;
                while (next < lines.Count && lines[next].Kind == Kind.Same)
                {
                    next++;
                }

                if (next < lines.Count && next - end <= 2 * context)
                {
                    end = next;
                    continue;
                }

                end = Math.Min(lines.Count, end + context);
                break;
            }

            if (text.Length == 0)
            {
                text.Append("--- ").Append(oldName).Append('\n');
                text.Append("+++ ").Append(newName).Append('\n');
            }

            int oldCount = 0, newCount = 0, oldStart = 0, newStart = 0;
            for (var j = start; j < end; j++)
            {
                if (lines[j].Kind != Kind.Added)
                {
                    oldCount++;
                    if (oldStart == 0) oldStart = lines[j].OldNumber;
                }

                if (lines[j].Kind != Kind.Removed)
                {
                    newCount++;
                    if (newStart == 0) newStart = lines[j].NewNumber;
                }
            }

            // As in git: an empty range starts at the line before it.
            if (oldCount == 0) oldStart = OldBefore(lines, start);
            if (newCount == 0) newStart = NewBefore(lines, start);

            text.Append("@@ -").Append(oldStart).Append(',').Append(oldCount)
                .Append(" +").Append(newStart).Append(',').Append(newCount).Append(" @@\n");
            for (var j = start; j < end; j++)
            {
                text.Append(lines[j].Kind switch { Kind.Removed => '-', Kind.Added => '+', _ => ' ' })
                    .Append(lines[j].Text).Append('\n');
            }

            i = end;
        }

        return text.ToString();
    }

    private static int OldBefore(IReadOnlyList<Line> lines, int index)
    {
        for (var j = index - 1; j >= 0; j--)
        {
            if (lines[j].OldNumber > 0) return lines[j].OldNumber;
        }

        return 0;
    }

    private static int NewBefore(IReadOnlyList<Line> lines, int index)
    {
        for (var j = index - 1; j >= 0; j--)
        {
            if (lines[j].NewNumber > 0) return lines[j].NewNumber;
        }

        return 0;
    }

    /// <summary>Shortest edit script of a[offset..offset+n) → b[offset..offset+m); null past maxEdits.</summary>
    private static List<(Kind, string)>? Myers(IReadOnlyList<string> a, IReadOnlyList<string> b, int offset, int n, int m, int maxEdits)
    {
        var limit = Math.Min(n + m, maxEdits);
        var size = 2 * limit + 3;
        var center = limit + 1;
        var v = new int[size];
        var trace = new List<int[]>();
        for (var d = 0; d <= limit; d++)
        {
            // What the step starts from, for walking back: v[k] for k in [-d, d].
            var saved = new int[2 * d + 1];
            Array.Copy(v, center - d, saved, 0, saved.Length);
            trace.Add(saved);

            for (var k = -d; k <= d; k += 2)
            {
                var x = k == -d || (k != d && v[center + k - 1] < v[center + k + 1])
                    ? v[center + k + 1]
                    : v[center + k - 1] + 1;
                var y = x - k;
                while (x < n && y < m && a[offset + x] == b[offset + y])
                {
                    x++;
                    y++;
                }

                v[center + k] = x;
                if (x >= n && y >= m)
                {
                    return Backtrack(a, b, offset, n, m, trace);
                }
            }
        }

        return null;
    }

    private static List<(Kind, string)> Backtrack(IReadOnlyList<string> a, IReadOnlyList<string> b, int offset, int n, int m, List<int[]> trace)
    {
        var reversed = new List<(Kind, string)>(n + m);
        int x = n, y = m;
        for (var d = trace.Count - 1; d >= 0; d--)
        {
            if (d == 0)
            {
                while (x > 0 && y > 0)
                {
                    reversed.Add((Kind.Same, a[offset + x - 1]));
                    x--;
                    y--;
                }

                break;
            }

            var saved = trace[d];
            int V(int k) => saved[k + d];
            var k = x - y;
            var prevK = k == -d || (k != d && V(k - 1) < V(k + 1)) ? k + 1 : k - 1;
            var prevX = V(prevK);
            var prevY = prevX - prevK;
            while (x > prevX && y > prevY)
            {
                reversed.Add((Kind.Same, a[offset + x - 1]));
                x--;
                y--;
            }

            if (x == prevX)
            {
                reversed.Add((Kind.Added, b[offset + y - 1]));
            }
            else
            {
                reversed.Add((Kind.Removed, a[offset + x - 1]));
            }

            x = prevX;
            y = prevY;
        }

        reversed.Reverse();
        return reversed;
    }
}
