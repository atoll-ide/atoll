using System.Collections.Generic;
using Atoll.Core.Files;

namespace Atoll.Core.Editing;

/// <summary>The changes of a text that .editorconfig asks for, as edits from the end to the start: each leaves the offsets of the next ones right.</summary>
public static class SaveRules
{
    public readonly record struct Edit(int Offset, int Length, string Text);

    public static string Characters(LineEnding ending) => ending switch
    {
        LineEnding.Lf => "\n",
        LineEnding.Cr => "\r",
        _ => "\r\n",
    };

    /// <param name="lineEnding">Every line break becomes this one; null leaves them alone.</param>
    /// <param name="finalNewline">Added to a text that does not end with a line break; null adds nothing. An empty text stays empty.</param>
    public static List<Edit> Edits(string text, bool trimTrailingWhitespace, string? finalNewline, LineEnding? lineEnding = null)
    {
        var edits = new List<Edit>();
        var target = lineEnding is { } ending ? Characters(ending) : null;
        var lineStart = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] is not ('\r' or '\n'))
            {
                continue;
            }

            var end = i;
            while (trimTrailingWhitespace && end > lineStart && text[end - 1] is (' ' or '\t'))
            {
                end--;
            }

            if (end < i)
            {
                edits.Add(new Edit(end, i - end, ""));
            }

            if (i == text.Length)
            {
                if (finalNewline is not null && end > lineStart)
                {
                    edits.Add(new Edit(i, 0, target ?? finalNewline));
                }

                break;
            }

            var length = text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
            if (target is not null && (length != target.Length || text[i] != target[0]))
            {
                edits.Add(new Edit(i, length, target));
            }

            i += length - 1;
            lineStart = i + 1;
        }

        edits.Reverse();
        return edits;
    }
}
