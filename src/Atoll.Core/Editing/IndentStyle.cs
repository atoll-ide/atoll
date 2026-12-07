using System;
using System.Collections.Generic;
using Atoll.Core.Localization;

namespace Atoll.Core.Editing;

/// <summary>How a file is indented: tabs, or spaces with a level size.</summary>
public readonly record struct IndentStyle(bool UseTabs, int Size)
{
    public static readonly IndentStyle Default = new(false, 4);

    /// <summary>One level of indentation as text.</summary>
    public string Unit => UseTabs ? "\t" : new string(' ', Size);

    /// <summary>For the status bar.</summary>
    public string Label => UseTabs ? L.T("indent.tabs", "Tabs") : L.T("indent.spaces", "Spaces: {0}", Size);

    /// <summary>
    /// Guesses the indentation of existing text from its first lines: tabs or spaces by majority,
    /// level size by the most common step between neighbouring indented lines. Steps of 1 are
    /// ignored (" * " lines of block comments). Text without indentation gives the fallback.
    /// </summary>
    public static IndentStyle Detect(string text, IndentStyle fallback, int maxLines = 2000)
    {
        var tabLines = 0;
        var spaceLines = 0;
        var steps = new Dictionary<int, int>();
        var previousSpaces = 0;
        var lines = 0;
        var pos = 0;

        while (pos < text.Length && lines < maxLines)
        {
            var end = text.IndexOf('\n', pos);
            if (end < 0)
            {
                end = text.Length;
            }

            lines++;
            var lineStart = pos;
            pos = end + 1;

            if (lineStart >= text.Length)
            {
                break;
            }

            var first = text[lineStart];
            if (first == '\t')
            {
                tabLines++;
                continue;
            }

            var spaces = 0;
            while (lineStart + spaces < end && text[lineStart + spaces] == ' ')
            {
                spaces++;
            }

            var restStart = lineStart + spaces;
            if (restStart >= end || text[restStart] is '\r' or '\n')
            {
                continue; // empty or whitespace-only line: says nothing
            }

            if (spaces > 0)
            {
                spaceLines++;
            }

            var step = Math.Abs(spaces - previousSpaces);
            if (step is >= 2 and <= 8)
            {
                steps[step] = steps.GetValueOrDefault(step) + 1;
            }

            previousSpaces = spaces;
        }

        if (tabLines == 0 && spaceLines == 0)
        {
            return fallback;
        }

        if (tabLines > spaceLines)
        {
            return new IndentStyle(true, fallback.Size);
        }

        var best = fallback.Size;
        var bestCount = 0;
        foreach (var (step, count) in steps)
        {
            if (count > bestCount || (count == bestCount && step < best))
            {
                best = step;
                bestCount = count;
            }
        }

        return new IndentStyle(false, best);
    }
}
