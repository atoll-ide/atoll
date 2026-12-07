using System.Collections.Generic;
using System.Linq;
using Atoll.Core.Editing;
using Xunit;

namespace Atoll.Core.Tests;

public class MultiCursorTests
{
    /// <summary>Applies the edits like the editor does: in the given (descending) order.</summary>
    private static string Apply(string text, MultiEdit edit)
    {
        var result = text;
        var last = int.MaxValue;
        foreach (var change in edit.Changes)
        {
            Assert.True(change.Offset <= last, "changes must come with descending offsets");
            last = change.Offset;
            result = result.Remove(change.Offset, change.RemovedLength).Insert(change.Offset, change.Inserted);
        }

        return result;
    }

    private static List<CaretRange> At(params int[] offsets) => offsets.Select(CaretRange.At).ToList();

    [Fact]
    public void Typing_GoesToEveryCaret_AndCaretsFollow()
    {
        var text = "ab\nab\nab";
        var edit = MultiCursor.Insert(At(1, 4, 7), "X");
        Assert.Equal("aXb\naXb\naXb", Apply(text, edit));
        Assert.Equal(At(2, 6, 10), edit.Carets);
    }

    [Fact]
    public void Typing_ReplacesSelections()
    {
        var edit = MultiCursor.Insert(new List<CaretRange> { new(0, 3), new(4, 7) }, "y");
        Assert.Equal("y y", Apply("foo foo", edit));
        Assert.Equal(At(1, 3), edit.Carets);
    }

    [Fact]
    public void Paste_OneLinePerCaret()
    {
        var edit = MultiCursor.Insert(At(0, 2), "", new[] { "1", "2" });
        Assert.Equal("1a\n2b", Apply("a\nb", edit));
    }

    [Fact]
    public void Backspace_AtStartOfFile_DoesNothing_AndCrLfGoesAsOne()
    {
        var text = new StringLineText("x\r\ny");
        var edit = MultiCursor.Backspace(text, At(0, 3));
        Assert.Equal("xy", Apply("x\r\ny", edit));
        Assert.Equal(At(0, 1), edit.Carets);
    }

    [Fact]
    public void Backspace_TwoCaretsSameCharacter_RemovesItOnce()
    {
        var text = new StringLineText("abc");
        var edit = MultiCursor.Backspace(text, new List<CaretRange> { new(0, 2), CaretRange.At(2) });
        Assert.Equal("c", Apply("abc", edit));
        Assert.Single(edit.Carets);
    }

    [Fact]
    public void Delete_RemovesNextCharacter()
    {
        var text = new StringLineText("ab\ncd");
        var edit = MultiCursor.Delete(text, At(0, 3, 5));
        Assert.Equal("b\nd", Apply("ab\ncd", edit));
    }

    [Fact]
    public void Move_UpDownKeepColumn_ClampedToShortLine()
    {
        var text = new StringLineText("hello\nhi\nworld");
        Assert.Equal(At(8), MultiCursor.Move(text, At(4), CaretMove.Down, extend: false));
        Assert.Equal(At(0), MultiCursor.Move(text, At(2), CaretMove.Up, extend: false));
        Assert.Equal(At(14), MultiCursor.Move(text, At(12), CaretMove.Down, extend: false));
    }

    [Fact]
    public void Move_ShiftExtends_ArrowCollapses()
    {
        var text = new StringLineText("abcdef");
        var extended = MultiCursor.Move(text, At(1, 4), CaretMove.Right, extend: true);
        Assert.Equal(new List<CaretRange> { new(1, 2), new(4, 5) }, extended);
        Assert.Equal(At(1, 4), MultiCursor.Move(text, extended, CaretMove.Left, extend: false));
    }

    [Fact]
    public void Move_CaretsThatMeet_Merge()
    {
        var text = new StringLineText("ab");
        Assert.Equal(At(0), MultiCursor.Move(text, At(0, 1), CaretMove.Left, extend: false));
    }

    [Fact]
    public void Home_GoesToFirstTextThenLineStart()
    {
        var text = new StringLineText("    code");
        Assert.Equal(At(4), MultiCursor.Move(text, At(7), CaretMove.Home, extend: false));
        Assert.Equal(At(0), MultiCursor.Move(text, At(4), CaretMove.Home, extend: false));
    }

    [Fact]
    public void WordMoves()
    {
        var text = new StringLineText("foo.bar  baz");
        Assert.Equal(At(3), MultiCursor.Move(text, At(0), CaretMove.WordRight, extend: false));
        Assert.Equal(At(9), MultiCursor.Move(text, At(4), CaretMove.WordRight, extend: false));
        Assert.Equal(At(4), MultiCursor.Move(text, At(9), CaretMove.WordLeft, extend: false));
    }

    [Fact]
    public void CtrlD_SelectsWordThenNextOccurrences_WrapsAround_StopsWhenAllTaken()
    {
        var text = new StringLineText("item = item + item;");
        var carets = MultiCursor.AddNextOccurrence(text, At(9))!; // inside the second "item"
        Assert.Equal(new List<CaretRange> { new(7, 11) }, carets);
        carets = MultiCursor.AddNextOccurrence(text, carets)!;
        Assert.Equal(new CaretRange(14, 18), carets[^1]);
        carets = MultiCursor.AddNextOccurrence(text, carets)!;
        Assert.Equal(new CaretRange(0, 4), carets[^1]); // wrapped to the start
        Assert.Null(MultiCursor.AddNextOccurrence(text, carets));
    }

    [Fact]
    public void CtrlD_OnSpace_DoesNothing()
    {
        Assert.Null(MultiCursor.AddNextOccurrence(new StringLineText("a  b"), At(2)));
    }

    [Fact]
    public void SelectAll_FindsEveryOccurrence()
    {
        var text = new StringLineText("x1 x1 x1");
        var all = MultiCursor.SelectAllOccurrences(text, At(1));
        Assert.Equal(3, all.Count);
        Assert.All(all, c => Assert.Equal(2, c.Length));
    }

    [Fact]
    public void AddCaretBelowAndAbove_KeepsColumn()
    {
        var text = new StringLineText("abcd\nab\nabcd");
        var carets = MultiCursor.AddCaretOnLine(text, At(3), above: false);
        Assert.Equal(At(3, 7), carets); // column 3 clamped to the end of "ab"
        carets = MultiCursor.AddCaretOnLine(text, carets, above: false);
        Assert.Equal(At(3, 7, 10), carets); // from the lowest caret (column 2)
        Assert.Equal(carets, MultiCursor.AddCaretOnLine(text, carets, above: false)); // no line below
    }

    [Fact]
    public void Copy_JoinsSelectionsTopToBottom_EmptyCaretsCopyTheirLine()
    {
        var text = new StringLineText("one\ntwo\nthree");
        var copied = MultiCursor.CopyText(text, new List<CaretRange> { new(8, 13), CaretRange.At(1) }, "\n");
        Assert.Equal("one\nthree", copied);
    }

    [Fact]
    public void Normalize_MergesOverlapping_KeepsEdgeNeighbours()
    {
        var merged = MultiCursor.Normalize(new List<CaretRange> { new(0, 4), new(2, 6), CaretRange.At(6), CaretRange.At(6) });
        Assert.Equal(new List<CaretRange> { new(0, 6), CaretRange.At(6) }, merged);
    }

    [Fact]
    public void ManyCarets_AreFast()
    {
        var lines = string.Join("\n", Enumerable.Repeat("some line of code", 1000));
        var text = new StringLineText(lines);
        var carets = Enumerable.Range(0, 1000).Select(i => CaretRange.At(i * 18)).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var edit = MultiCursor.Insert(carets, "x");
        var moved = MultiCursor.Move(text, carets, CaretMove.Down, extend: false);
        clock.Stop();
        Assert.Equal(1000, edit.Changes.Count);
        Assert.Equal(1000, moved.Count); // the last line's caret goes to the end of the text
        Assert.True(clock.ElapsedMilliseconds < 200, $"{clock.ElapsedMilliseconds} ms");
    }
}
