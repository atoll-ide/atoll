using System;
using System.Collections.Generic;

namespace MarkdownPreview.Core;

/// <summary>Source lines ↔ preview blocks: for scrolling the preview along with the code.</summary>
public static class LineMap
{
    /// <summary>Offsets where the lines start ("\n", "\r\n" and "\r" all end a line).</summary>
    public static int[] LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
                starts.Add(i + 1);
            }
            else if (c is '\n' or '\r')
            {
                starts.Add(i + 1);
            }
        }

        return starts.ToArray();
    }

    /// <summary>Zero-based line of an offset.</summary>
    public static int LineOf(int[] lineStarts, int offset)
    {
        var index = Array.BinarySearch(lineStarts, offset);
        return index >= 0 ? index : Math.Max(0, ~index - 1);
    }

    /// <summary>
    /// The top-level block at a (fractional, zero-based) source line and how far into it the line is
    /// (0 = its top, 1 = its bottom). Lines between blocks belong to the end of the block above.
    /// </summary>
    public static (int Index, double Fraction) Locate(IReadOnlyList<PreviewBlock> blocks, double line)
    {
        if (blocks.Count == 0 || line <= blocks[0].CurrentLine)
        {
            return (0, 0);
        }

        // The last block that starts at or above the line.
        int low = 0, high = blocks.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (blocks[middle].CurrentLine <= line)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        var block = blocks[low];
        var height = block.CurrentEndLine + 1 - block.CurrentLine;
        var fraction = height > 0 ? (line - block.CurrentLine) / height : 0;
        return (low, Math.Clamp(fraction, 0, 1));
    }
}

/// <summary>Which blocks survive an edit: the ones before and after the changed part keep their controls.</summary>
public static class BlockMerge
{
    /// <summary>Number of equal blocks (by source text) at the start and at the end of both lists; they never overlap.</summary>
    public static (int Prefix, int Suffix) Common(IReadOnlyList<PreviewBlock> before, IReadOnlyList<PreviewBlock> after)
    {
        var prefix = 0;
        var max = Math.Min(before.Count, after.Count);
        while (prefix < max && before[prefix].Source == after[prefix].Source)
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < max - prefix && before[before.Count - 1 - suffix].Source == after[after.Count - 1 - suffix].Source)
        {
            suffix++;
        }

        return (prefix, suffix);
    }
}
