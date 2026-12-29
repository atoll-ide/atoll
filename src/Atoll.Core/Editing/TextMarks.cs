using System;
using System.Collections.Generic;

namespace Atoll.Core.Editing;

/// <summary>
/// Ranges of a text with a value each, sorted by start and not overlapping, that follow its edits: what a language
/// server said about the text stays in place until it answers again. A plain list, not a tree: an edit moves every
/// mark after it, which takes a fraction of a millisecond even for the names of a very long file.
/// </summary>
public sealed class TextMarks<T>
{
    private List<(int Start, int Length, T Value)> _marks = [];

    public int Count => _marks.Count;

    public (int Start, int Length, T Value) this[int index] => _marks[index];

    /// <summary>Takes other marks; false when they are the same as now (nothing to draw again).</summary>
    public bool Replace(List<(int Start, int Length, T Value)> marks)
    {
        if (marks.Count == _marks.Count)
        {
            var same = true;
            for (var i = 0; same && i < marks.Count; i++)
            {
                same = marks[i].Start == _marks[i].Start && marks[i].Length == _marks[i].Length
                       && EqualityComparer<T>.Default.Equals(marks[i].Value, _marks[i].Value);
            }

            if (same)
            {
                return false;
            }
        }

        _marks = marks;
        return true;
    }

    /// <summary>The first mark that ends after the offset, or starts at it.</summary>
    public int IndexFrom(int offset)
    {
        var low = 0;
        var high = _marks.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            var mark = _marks[middle];
            if (mark.Start < offset && mark.Start + mark.Length <= offset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>
    /// The text changed: <paramref name="removed"/> characters at the offset were replaced by <paramref name="inserted"/>.
    /// Marks after it move. A mark the change is inside of grows or shrinks if the new text can be a part of it
    /// (<paramref name="joins"/>: letters typed into a name), also when it is typed at its end; other marks it touches go.
    /// </summary>
    public void Edit(int offset, int removed, int inserted, bool joins)
    {
        var delta = inserted - removed;
        var changeEnd = offset + removed;
        var kept = 0;
        for (var i = 0; i < _marks.Count; i++)
        {
            var (start, length, value) = _marks[i];
            var end = start + length;
            if (end < offset || end == offset && (length == 0 || removed > 0 || !joins))
            {
                // before the change
            }
            else if (start >= changeEnd)
            {
                start += delta;
            }
            else if (joins && length > 0 && start <= offset && changeEnd <= end && length + delta > 0)
            {
                length += delta;
            }
            else
            {
                continue;
            }

            _marks[kept++] = (start, length, value);
        }

        _marks.RemoveRange(kept, _marks.Count - kept);
    }
}
