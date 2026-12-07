using System;
using System.Collections.Generic;
using System.Linq;

namespace Atoll.Core.Editing;

/// <summary>Commenting out and back in, as in VS Code (Ctrl+/ and Shift+Alt+A).</summary>
public static class CommentRules
{
    /// <summary>
    /// Toggles a line comment on the given lines. When every non-blank line already starts with
    /// <paramref name="token"/>, the token (and one space after it) is removed; otherwise every
    /// non-blank line gets "token " at the smallest indentation of them, so the block stays aligned.
    /// Blank lines are left alone.
    /// </summary>
    public static string[] ToggleLineComment(IReadOnlyList<string> lines, string token)
    {
        var result = lines.ToArray();
        var nonBlank = Enumerable.Range(0, lines.Count).Where(i => lines[i].Trim().Length > 0).ToList();
        if (nonBlank.Count == 0)
        {
            return result;
        }

        var allCommented = nonBlank.All(i => lines[i].TrimStart(' ', '\t').StartsWith(token, StringComparison.Ordinal));
        if (allCommented)
        {
            foreach (var i in nonBlank)
            {
                var line = lines[i];
                var start = line.Length - line.TrimStart(' ', '\t').Length;
                var end = start + token.Length;
                if (end < line.Length && line[end] == ' ')
                {
                    end++;
                }

                result[i] = line[..start] + line[end..];
            }

            return result;
        }

        var column = nonBlank.Min(i => lines[i].Length - lines[i].TrimStart(' ', '\t').Length);
        foreach (var i in nonBlank)
        {
            result[i] = lines[i][..column] + token + " " + lines[i][column..];
        }

        return result;
    }

    /// <summary>
    /// Wraps text in a block comment, or unwraps it when it already is one (spaces around the text
    /// and one space inside the markers are kept as they were).
    /// </summary>
    public static string ToggleBlockComment(string text, string open, string close)
    {
        var trimmedStart = text.TrimStart();
        var lead = text[..(text.Length - trimmedStart.Length)];
        var trimmed = trimmedStart.TrimEnd();
        var trail = trimmedStart[trimmed.Length..];

        if (trimmed.Length >= open.Length + close.Length
            && trimmed.StartsWith(open, StringComparison.Ordinal)
            && trimmed.EndsWith(close, StringComparison.Ordinal))
        {
            var inner = trimmed[open.Length..^close.Length];
            if (inner.StartsWith(' '))
            {
                inner = inner[1..];
            }

            if (inner.EndsWith(' '))
            {
                inner = inner[..^1];
            }

            return lead + inner + trail;
        }

        return lead + open + " " + trimmed + " " + close + trail;
    }
}
