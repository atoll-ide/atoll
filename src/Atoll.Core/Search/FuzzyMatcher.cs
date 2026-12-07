using System;
using System.IO;

namespace Atoll.Core.Search;

/// <summary>
/// Fuzzy matching for "go to file" and the command palette: the query characters must appear
/// in the candidate in order, but not necessarily next to each other ("mwf" matches "MainWindow.Files.cs").
/// Higher score = better match. Null = no match.
/// </summary>
public static class FuzzyMatcher
{
    /// <summary>Bonus added when the whole query matches inside the file name, not only across folders.</summary>
    public const int FileNameBonus = 1000;

    public static int? Score(string query, string candidate)
    {
        query = query.Replace(" ", "");
        if (query.Length == 0)
        {
            return 0;
        }

        var score = 0;
        var position = 0;
        var previous = -2;
        var first = -1;

        foreach (var q in query)
        {
            var lower = char.ToLowerInvariant(q);
            var found = -1;
            for (; position < candidate.Length; position++)
            {
                if (char.ToLowerInvariant(candidate[position]) == lower)
                {
                    found = position;
                    break;
                }
            }

            if (found < 0)
            {
                return null;
            }

            if (first < 0)
            {
                first = found;
            }

            var points = 1;
            if (found == previous + 1)
            {
                points += 6; // consecutive characters
            }

            if (IsWordStart(candidate, found))
            {
                points += 8; // start of a word: after a separator or a camelCase hump
            }
            else if (previous >= 0 && found > previous + 1)
            {
                points -= Math.Min(found - previous - 1, 4); // gap inside a word
            }

            if (candidate[found] == q)
            {
                points += 1; // same letter case
            }

            score += points;
            previous = found;
            position = found + 1;
        }

        score -= Math.Min(first, 10);         // prefer matches near the start
        score -= candidate.Length / 20;       // prefer shorter candidates
        return score;
    }

    /// <summary>Scores a relative file path, strongly preferring matches inside the file name.</summary>
    public static int? ScorePath(string query, string relativePath)
    {
        var name = Path.GetFileName(relativePath);
        if (Score(query, name) is { } inName)
        {
            return inName + FileNameBonus;
        }

        return Score(query, relativePath);
    }

    private static bool IsWordStart(string s, int index)
    {
        if (index == 0)
        {
            return true;
        }

        var previous = s[index - 1];
        if (previous is '/' or '\\' or '.' or '_' or '-' or ' ')
        {
            return true;
        }

        return char.IsUpper(s[index]) && char.IsLower(previous);
    }
}
