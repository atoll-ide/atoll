using System;
using System.Collections.Generic;
using System.Linq;

namespace Atoll.Core.Editing;

/// <summary>A caret with its selection: <see cref="Anchor"/> stays, <see cref="Caret"/> moves (equal — no selection).</summary>
public readonly record struct CaretRange(int Anchor, int Caret)
{
    public int Start => Math.Min(Anchor, Caret);
    public int End => Math.Max(Anchor, Caret);
    public int Length => End - Start;
    public bool IsEmpty => Anchor == Caret;

    public static CaretRange At(int offset) => new(offset, offset);
}

/// <summary>One replacement in the text: <see cref="RemovedLength"/> characters at <see cref="Offset"/> become <see cref="Inserted"/>.</summary>
public readonly record struct TextChange(int Offset, int RemovedLength, string Inserted);

/// <summary>The text as the multi-cursor logic needs it, without copying a large document into a string.</summary>
public interface ILineText
{
    int Length { get; }
    int LineCount { get; }

    /// <summary>0-based line of an offset.</summary>
    int LineOf(int offset);

    int LineStart(int line);

    /// <summary>Length of the line without its line break.</summary>
    int LineLength(int line);

    char CharAt(int offset);

    string Text(int offset, int length);

    /// <summary>First occurrence of <paramref name="value"/> in [start, start+count), ordinal; -1 if none.</summary>
    int IndexOf(string value, int start, int count);
}

/// <summary>A plain string as <see cref="ILineText"/> (tests, small texts).</summary>
public sealed class StringLineText : ILineText
{
    private readonly string _text;
    private readonly List<int> _starts = new() { 0 };

    public StringLineText(string text)
    {
        _text = text;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                _starts.Add(i + 1);
            }
            else if (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n'))
            {
                _starts.Add(i + 1);
            }
        }
    }

    public int Length => _text.Length;
    public int LineCount => _starts.Count;

    public int LineOf(int offset)
    {
        var index = _starts.BinarySearch(offset);
        return index >= 0 ? index : ~index - 1;
    }

    public int LineStart(int line) => _starts[line];

    public int LineLength(int line)
    {
        var end = line + 1 < _starts.Count ? _starts[line + 1] : _text.Length;
        while (end > _starts[line] && _text[end - 1] is '\n' or '\r')
        {
            end--;
        }

        return end - _starts[line];
    }

    public char CharAt(int offset) => _text[offset];
    public string Text(int offset, int length) => _text.Substring(offset, length);
    public int IndexOf(string value, int start, int count) => _text.IndexOf(value, start, count, StringComparison.Ordinal);
}

/// <summary>Edits to make and where the carets end up after them.</summary>
public sealed record MultiEdit(IReadOnlyList<TextChange> Changes, IReadOnlyList<CaretRange> Carets);

public enum CaretMove { Left, Right, WordLeft, WordRight, Home, End, Up, Down }

/// <summary>
/// Several carets editing at once (Alt+click, Ctrl+D, Ctrl+Alt+↑/↓). The carets are kept in the order they
/// were added (the last one is the "main" one that Ctrl+D continues from); edits are returned with
/// descending offsets, so applying them one after another keeps the earlier offsets valid.
/// </summary>
public static class MultiCursor
{
    /// <summary>Removes duplicates and merges overlapping selections; keeps the order of addition.</summary>
    /// <remarks>
    /// Sorted by position with neighbours merged (n·log n — "select all occurrences" can give thousands);
    /// the last added caret, the main one, stays last.
    /// </remarks>
    public static List<CaretRange> Normalize(IEnumerable<CaretRange> carets)
    {
        var list = carets.ToList();
        if (list.Count <= 1)
        {
            return list;
        }

        var mainIndex = list.Count - 1;
        var order = Enumerable.Range(0, list.Count).OrderBy(i => list[i].Start).ThenBy(i => list[i].End).ToList();
        var merged = new List<(CaretRange Range, bool IsMain)>();
        foreach (var i in order)
        {
            var caret = list[i];
            var isMain = i == mainIndex;
            if (merged.Count > 0 && Overlaps(merged[^1].Range, caret))
            {
                var (other, otherMain) = merged[^1];
                var start = Math.Min(other.Start, caret.Start);
                var end = Math.Max(other.End, caret.End);
                var forward = (isMain ? caret : other).Caret >= (isMain ? caret : other).Anchor;
                merged[^1] = (forward ? new CaretRange(start, end) : new CaretRange(end, start), otherMain || isMain);
            }
            else
            {
                merged.Add((caret, isMain));
            }
        }

        var result = merged.Where(m => !m.IsMain).Select(m => m.Range).ToList();
        result.AddRange(merged.Where(m => m.IsMain).Select(m => m.Range));
        return result;
    }

    /// <summary>Same place, or one inside the other: two carets at a selection's edge stay separate.</summary>
    private static bool Overlaps(CaretRange a, CaretRange b)
    {
        if (a.IsEmpty && b.IsEmpty)
        {
            return a.Start == b.Start;
        }

        if (a.IsEmpty)
        {
            return b.Start < a.Start && a.Start < b.End;
        }

        if (b.IsEmpty)
        {
            return a.Start < b.Start && b.Start < a.End;
        }

        return a.Start < b.End && b.Start < a.End;
    }

    /// <summary>Typing: each selection is replaced (or text inserted at each caret). <paramref name="perCaret"/> — one text per caret (pasting lines).</summary>
    public static MultiEdit Insert(IReadOnlyList<CaretRange> carets, string text, IReadOnlyList<string>? perCaret = null) =>
        Edit(carets, (c, i) => (c.Start, c.Length, perCaret is not null && perCaret.Count == carets.Count ? perCaret[i] : text));

    public static MultiEdit Backspace(ILineText text, IReadOnlyList<CaretRange> carets) =>
        Edit(carets, (c, _) =>
        {
            if (!c.IsEmpty)
            {
                return (c.Start, c.Length, "");
            }

            if (c.Start == 0)
            {
                return (0, 0, "");
            }

            // A line break \r\n goes as one.
            var length = c.Start >= 2 && text.CharAt(c.Start - 1) == '\n' && text.CharAt(c.Start - 2) == '\r' ? 2
                : char.IsLowSurrogate(text.CharAt(c.Start - 1)) && c.Start >= 2 ? 2 : 1;
            return (c.Start - length, length, "");
        });

    public static MultiEdit Delete(ILineText text, IReadOnlyList<CaretRange> carets) =>
        Edit(carets, (c, _) =>
        {
            if (!c.IsEmpty)
            {
                return (c.Start, c.Length, "");
            }

            if (c.Start >= text.Length)
            {
                return (c.Start, 0, "");
            }

            var length = c.Start + 1 < text.Length && text.CharAt(c.Start) == '\r' && text.CharAt(c.Start + 1) == '\n' ? 2
                : char.IsHighSurrogate(text.CharAt(c.Start)) && c.Start + 1 < text.Length ? 2 : 1;
            return (c.Start, length, "");
        });

    /// <summary>
    /// Builds the edits from one change per caret (offset, removed, inserted) and computes the new
    /// carets: each ends after its inserted text, shifted by the changes before it.
    /// </summary>
    private static MultiEdit Edit(IReadOnlyList<CaretRange> carets, Func<CaretRange, int, (int Offset, int Removed, string Inserted)> change)
    {
        var planned = carets.Select((c, i) => (Index: i, Change: change(c, i))).OrderBy(p => p.Change.Offset).ToList();
        var newCarets = new CaretRange[carets.Count];
        var changes = new List<TextChange>();
        var shift = 0;
        var lastEnd = -1;
        foreach (var (index, (offset, removed, inserted)) in planned)
        {
            // Two carets deleting the same character: the second removes nothing more.
            var from = Math.Max(offset, lastEnd);
            var removeLength = Math.Max(0, offset + removed - from);
            if (removeLength > 0 || inserted.Length > 0)
            {
                changes.Add(new TextChange(from, removeLength, inserted));
            }

            newCarets[index] = CaretRange.At(from + shift + inserted.Length);
            shift += inserted.Length - removeLength;
            lastEnd = Math.Max(lastEnd, offset + removed);
        }

        changes.Reverse();
        return new MultiEdit(changes, Normalize(newCarets));
    }

    /// <summary>Moves every caret; with <paramref name="extend"/> the selections grow instead of collapsing.</summary>
    public static List<CaretRange> Move(ILineText text, IReadOnlyList<CaretRange> carets, CaretMove move, bool extend)
    {
        var result = new List<CaretRange>(carets.Count);
        foreach (var c in carets)
        {
            int target;
            if (!extend && !c.IsEmpty && move is CaretMove.Left or CaretMove.Right)
            {
                // Like a single caret: an arrow first collapses the selection to its side.
                target = move == CaretMove.Left ? c.Start : c.End;
            }
            else
            {
                target = Target(text, c.Caret, move);
            }

            result.Add(extend ? new CaretRange(c.Anchor, target) : CaretRange.At(target));
        }

        return Normalize(result);
    }

    private static int Target(ILineText text, int offset, CaretMove move)
    {
        var line = text.LineOf(offset);
        var lineStart = text.LineStart(line);
        var lineEnd = lineStart + text.LineLength(line);
        switch (move)
        {
            case CaretMove.Left:
                if (offset == lineStart)
                {
                    return line == 0 ? 0 : text.LineStart(line - 1) + text.LineLength(line - 1);
                }

                return offset - (offset >= 2 && char.IsLowSurrogate(text.CharAt(offset - 1)) ? 2 : 1);
            case CaretMove.Right:
                if (offset >= lineEnd)
                {
                    return line + 1 < text.LineCount ? text.LineStart(line + 1) : offset;
                }

                return offset + (char.IsHighSurrogate(text.CharAt(offset)) && offset + 1 < lineEnd ? 2 : 1);
            case CaretMove.Home:
            {
                // First press: to the first non-blank character; at it already: to the line start.
                var firstText = lineStart;
                while (firstText < lineEnd && text.CharAt(firstText) is ' ' or '\t')
                {
                    firstText++;
                }

                return offset == firstText ? lineStart : firstText;
            }
            case CaretMove.End:
                return lineEnd;
            case CaretMove.Up or CaretMove.Down:
            {
                var target = move == CaretMove.Up ? line - 1 : line + 1;
                if (target < 0)
                {
                    return 0;
                }

                if (target >= text.LineCount)
                {
                    return text.Length;
                }

                return text.LineStart(target) + Math.Min(offset - lineStart, text.LineLength(target));
            }
            case CaretMove.WordLeft:
            {
                var i = offset;
                while (i > lineStart && char.IsWhiteSpace(text.CharAt(i - 1))) i--;
                if (i == lineStart) return i == offset ? Target(text, offset, CaretMove.Left) : i;
                var word = IsWordChar(text.CharAt(i - 1));
                while (i > lineStart && !char.IsWhiteSpace(text.CharAt(i - 1)) && IsWordChar(text.CharAt(i - 1)) == word) i--;
                return i;
            }
            case CaretMove.WordRight:
            {
                var i = offset;
                if (i >= lineEnd) return Target(text, offset, CaretMove.Right);
                var word = IsWordChar(text.CharAt(i));
                while (i < lineEnd && !char.IsWhiteSpace(text.CharAt(i)) && IsWordChar(text.CharAt(i)) == word) i++;
                while (i < lineEnd && char.IsWhiteSpace(text.CharAt(i))) i++;
                return i;
            }
            default:
                return offset;
        }
    }

    public static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>The word around an offset, or null (the caret is between spaces or signs).</summary>
    public static CaretRange? WordAt(ILineText text, int offset)
    {
        var line = text.LineOf(offset);
        var lineStart = text.LineStart(line);
        var lineEnd = lineStart + text.LineLength(line);
        var start = offset;
        var end = offset;
        while (start > lineStart && IsWordChar(text.CharAt(start - 1))) start--;
        while (end < lineEnd && IsWordChar(text.CharAt(end))) end++;
        return end > start ? new CaretRange(start, end) : null;
    }

    /// <summary>
    /// Ctrl+D: with an empty main caret, selects the word under it; otherwise adds a selection of the next
    /// occurrence of the main selection's text after it (wrapping around), skipping ones already selected.
    /// Null when there is nothing more to add.
    /// </summary>
    public static List<CaretRange>? AddNextOccurrence(ILineText text, IReadOnlyList<CaretRange> carets)
    {
        if (carets.Count == 0)
        {
            return null;
        }

        var main = carets[^1];
        if (main.IsEmpty)
        {
            if (WordAt(text, main.Caret) is not { } word)
            {
                return null;
            }

            return carets.Take(carets.Count - 1).Append(word).ToList();
        }

        var needle = text.Text(main.Start, main.Length);
        var from = main.End;
        for (var pass = 0; pass < 2; pass++)
        {
            var start = pass == 0 ? from : 0;
            var count = pass == 0 ? text.Length - from : from;
            while (count >= needle.Length)
            {
                var found = text.IndexOf(needle, start, count);
                if (found < 0)
                {
                    break;
                }

                var candidate = new CaretRange(found, found + needle.Length);
                if (!carets.Any(c => c.Start == candidate.Start && c.End == candidate.End))
                {
                    return carets.Append(candidate).ToList();
                }

                count -= found + 1 - start;
                start = found + 1;
            }
        }

        return null;
    }

    /// <summary>Ctrl+Shift+L: every occurrence of the main selection (or the word under the caret).</summary>
    public static List<CaretRange> SelectAllOccurrences(ILineText text, IReadOnlyList<CaretRange> carets, int limit = 10_000)
    {
        var current = carets.ToList();
        if (current.Count > 0 && current[^1].IsEmpty && WordAt(text, current[^1].Caret) is { } word)
        {
            current[^1] = word;
        }

        if (current.Count == 0 || current[^1].IsEmpty)
        {
            return current;
        }

        var needle = text.Text(current[^1].Start, current[^1].Length);
        var result = new List<CaretRange>();
        var start = 0;
        while (result.Count < limit)
        {
            var found = text.IndexOf(needle, start, text.Length - start);
            if (found < 0)
            {
                break;
            }

            result.Add(new CaretRange(found, found + needle.Length));
            start = found + Math.Max(1, needle.Length);
        }

        return result;
    }

    /// <summary>Ctrl+Alt+↑/↓: a new caret on the line above/below the outermost one, at the same column.</summary>
    public static List<CaretRange> AddCaretOnLine(ILineText text, IReadOnlyList<CaretRange> carets, bool above)
    {
        if (carets.Count == 0)
        {
            return new List<CaretRange>();
        }

        var edge = above ? carets.MinBy(c => c.Caret) : carets.MaxBy(c => c.Caret);
        var line = text.LineOf(edge.Caret);
        var column = edge.Caret - text.LineStart(line);
        var target = above ? line - 1 : line + 1;
        if (target < 0 || target >= text.LineCount)
        {
            return carets.ToList();
        }

        var offset = text.LineStart(target) + Math.Min(column, text.LineLength(target));
        return Normalize(carets.Append(CaretRange.At(offset)));
    }

    /// <summary>Copy with several carets: the selected texts (or whole lines for empty carets) one per line, top to bottom.</summary>
    public static string CopyText(ILineText text, IReadOnlyList<CaretRange> carets, string newline) =>
        string.Join(newline, carets.OrderBy(c => c.Start).Select(c => c.IsEmpty
            ? text.Text(text.LineStart(text.LineOf(c.Caret)), text.LineLength(text.LineOf(c.Caret)))
            : text.Text(c.Start, c.Length)));
}
