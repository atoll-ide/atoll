using System.Collections.Generic;

namespace Atoll.Core.Editing;

/// <summary>Collects words (identifiers) from text for "complete from open files".</summary>
public static class WordCollector
{
    /// <summary>
    /// Adds every word of at least <paramref name="minLength"/> characters that does not start with
    /// a digit. Words longer than 64 characters (hashes, minified code) are skipped.
    /// </summary>
    public static void Collect(string text, ISet<string> into, int minLength = 3)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (!CompletionRanking.IsWordChar(text[i]))
            {
                i++;
                continue;
            }

            var start = i;
            while (i < text.Length && CompletionRanking.IsWordChar(text[i]))
            {
                i++;
            }

            var length = i - start;
            if (length >= minLength && length <= 64 && !char.IsDigit(text[start])
                && !(text[start] == '$' && length == 1))
            {
                into.Add(text.Substring(start, length));
            }
        }
    }
}
