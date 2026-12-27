using System;
using System.Collections.Generic;
using System.Linq;

namespace Atoll.Core.Editing;

/// <summary>
/// One conflict block left by git in a file (0-based lines):
/// <c>&lt;&lt;&lt;&lt;&lt;&lt;&lt; ours</c> … [<c>||||||| base</c> …] <c>=======</c> … <c>&gt;&gt;&gt;&gt;&gt;&gt;&gt; theirs</c>.
/// </summary>
[PluginApi]
public sealed record MergeConflict(int StartLine, int? BaseLine, int SeparatorLine, int EndLine, string OursLabel, string TheirsLabel)
{
    public int OursFirst => StartLine + 1;
    public int OursCount => (BaseLine ?? SeparatorLine) - StartLine - 1;
    public int TheirsFirst => SeparatorLine + 1;
    public int TheirsCount => EndLine - SeparatorLine - 1;
    public int BaseCount => BaseLine is { } b ? SeparatorLine - b - 1 : 0;
}

[PluginApi]
public enum ConflictChoice
{
    Ours,
    Theirs,

    /// <summary>Ours, then theirs.</summary>
    Both,
}

[PluginApi]
public static class MergeConflicts
{
    private const int MarkerLength = 7;

    /// <summary>Complete blocks only; a broken one (no "=======" or no end) is skipped.</summary>
    public static List<MergeConflict> Find(IReadOnlyList<string> lines)
    {
        var result = new List<MergeConflict>();
        var i = 0;
        while (i < lines.Count)
        {
            if (!IsMarker(lines[i], '<'))
            {
                i++;
                continue;
            }

            var start = i;
            int? baseLine = null;
            int? separator = null;
            int? end = null;
            for (var j = start + 1; j < lines.Count; j++)
            {
                if (IsMarker(lines[j], '<'))
                {
                    break; // a new block began before this one ended
                }

                if (separator is null && IsMarker(lines[j], '|'))
                {
                    baseLine ??= j;
                }
                else if (separator is null && IsSeparator(lines[j]))
                {
                    separator = j;
                }
                else if (separator is not null && IsMarker(lines[j], '>'))
                {
                    end = j;
                    break;
                }
            }

            if (separator is { } s && end is { } e)
            {
                result.Add(new MergeConflict(start, baseLine, s, e, Label(lines[start]), Label(lines[e])));
                i = e + 1;
            }
            else
            {
                i = start + 1;
            }
        }

        return result;
    }

    /// <summary>The lines that replace the whole block (markers included) for a choice.</summary>
    public static List<string> Resolve(IReadOnlyList<string> lines, MergeConflict conflict, ConflictChoice choice)
    {
        var ours = lines.Skip(conflict.OursFirst).Take(conflict.OursCount);
        var theirs = lines.Skip(conflict.TheirsFirst).Take(conflict.TheirsCount);
        return choice switch
        {
            ConflictChoice.Ours => ours.ToList(),
            ConflictChoice.Theirs => theirs.ToList(),
            _ => ours.Concat(theirs).ToList(),
        };
    }

    /// <summary>Whether the text still has a conflict marker line (to warn before "resolved").</summary>
    public static bool HasMarkers(string text) => Find(LineDiff.SplitLines(text)).Count > 0;

    private static bool IsMarker(string line, char c) =>
        line.Length >= MarkerLength && line.AsSpan(0, MarkerLength).IndexOfAnyExcept(c) < 0
        && (line.Length == MarkerLength || line[MarkerLength] == ' ');

    private static bool IsSeparator(string line) => line.TrimEnd() == "=======";

    private static string Label(string marker) => marker.Length > MarkerLength ? marker[(MarkerLength + 1)..].Trim() : "";
}
