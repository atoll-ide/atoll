using Atoll.Core.Editing;

namespace Atoll.Core.Tests;

public class TextEditsTests
{
    private static FileTextEdit E(int sl, int sc, int el, int ec, string text) => new("f", sl, sc, el, ec, text);

    [Fact]
    public void Applies_edits_in_any_order()
    {
        var text = "let a = 1;\nlet b = 2;\n";
        var result = TextEdits.Apply(text, new[] { E(0, 4, 0, 5, "x"), E(1, 4, 1, 5, "y") });

        Assert.Equal("let x = 1;\nlet y = 2;\n", result);
    }

    [Fact]
    public void Crlf_lines_and_positions_past_the_end()
    {
        var text = "a\r\nbb\r\n";

        Assert.Equal(new[] { 0, 3, 7 }, TextEdits.LineStarts(text));
        Assert.Equal(5, TextEdits.Offset(text, TextEdits.LineStarts(text), 1, 99)); // end of "bb", not inside "\r\n"
        Assert.Equal("a\r\nbbX\r\n", TextEdits.Apply(text, new[] { E(1, 50, 1, 50, "X") }));
        Assert.Equal("a\r\nbb\r\nZ", TextEdits.Apply(text, new[] { E(9, 0, 9, 0, "Z") }));
    }

    [Fact]
    public void Inserts_at_one_place_keep_their_order()
    {
        var result = TextEdits.Apply("x", new[] { E(0, 0, 0, 0, "1"), E(0, 0, 0, 0, "2") });

        Assert.Equal("12x", result);
    }

    [Fact]
    public void Overlapping_edit_is_dropped()
    {
        var result = TextEdits.Apply("abcdef", new[] { E(0, 1, 0, 4, "X"), E(0, 3, 0, 5, "Y") });

        Assert.Equal("abcYf", result);
    }

    [Fact]
    public void Narrow_keeps_only_the_changed_middle()
    {
        var text = "if (a){\n  b();\n}";
        var (start, end, newText) = TextEdits.Narrow(text, 0, text.Length, "if (a) {\n  b();\n}");

        Assert.Equal((6, 6, " "), (start, end, newText));
    }

    [Fact]
    public void Narrow_of_equal_text_changes_nothing()
    {
        var (start, end, newText) = TextEdits.Narrow("abc", 0, 3, "abc");

        Assert.Equal(start, end);
        Assert.Equal("", newText);
    }

    [Fact]
    public void Narrow_with_repeated_characters_does_not_overlap()
    {
        var (start, end, newText) = TextEdits.Narrow("aaaa", 0, 4, "aa");

        Assert.Equal("aa", "aaaa".Remove(start, end - start).Insert(start, newText));
    }

    [Fact]
    public void Workspace_edit_files_ignore_case()
    {
        var edit = new WorkspaceEdit(new[] { new FileTextEdit(@"C:\a.cs", 0, 0, 0, 0, ""), new FileTextEdit(@"c:\A.cs", 0, 0, 0, 0, "") });

        Assert.Single(edit.Files);
    }
}

public class IndentFoldingTests
{
    [Fact]
    public void Blocks_by_indentation_without_trailing_blank_lines()
    {
        var text = "class A:\n    def f(self):\n        pass\n\n    def g(self):\n        return 1\n\nx = 1\n";
        var ranges = IndentFolding.Compute(text);

        Assert.Contains(new FoldingRangeInfo(0, 5), ranges);
        Assert.Contains(new FoldingRangeInfo(1, 2), ranges);
        Assert.Contains(new FoldingRangeInfo(4, 5), ranges);
        Assert.DoesNotContain(ranges, r => r.StartLine == 7);
    }

    [Fact]
    public void Braces_keep_the_closing_line_visible()
    {
        var ranges = IndentFolding.Compute("function f() {\n  a();\n  b();\n}\n");

        Assert.Equal(new[] { new FoldingRangeInfo(0, 2) }, ranges);
    }

    [Fact]
    public void Tabs_count_to_the_next_stop()
    {
        var ranges = IndentFolding.Compute("a\n\tb\n  \tc\nd", tabSize: 4);

        Assert.Equal(new[] { new FoldingRangeInfo(0, 2) }, ranges);
    }

    [Fact]
    public void Region_markers_but_not_names_that_start_with_region()
    {
        var text = "// #region Setup\nx();\n// #endregion\n#region Other\ny\n#endregion\nregion_id = 5\nendregion = 1\n";
        var regions = IndentFolding.Compute(text).Where(r => r.Kind == "region").ToList();

        Assert.Equal(new[] { new FoldingRangeInfo(0, 2, "region"), new FoldingRangeInfo(3, 5, "region") }, regions);
    }
}

public class SymbolOutlineTests
{
    private static DocumentSymbolInfo S(string name, int start, int end, params DocumentSymbolInfo[] children) =>
        new(name, null, SymbolKind.Class, start, 0, end, 1, start, 0, children);

    [Fact]
    public void Path_at_a_position_is_outermost_first()
    {
        var symbols = new[] { S("A", 0, 10, S("f", 1, 3), S("g", 4, 8, S("inner", 5, 6))), S("B", 11, 20) };

        Assert.Equal(new[] { "A", "g", "inner" }, SymbolOutline.PathAt(symbols, 5, 0).Select(s => s.Name));
        Assert.Equal(new[] { "A" }, SymbolOutline.PathAt(symbols, 9, 0).Select(s => s.Name));
        Assert.Empty(SymbolOutline.PathAt(symbols, 30, 0));
    }

    [Fact]
    public void Flatten_gives_depth_in_document_order()
    {
        var symbols = new[] { S("B", 11, 20), S("A", 0, 10, S("f", 1, 3)) };

        Assert.Equal(new[] { ("A", 0), ("f", 1), ("B", 0) },
            SymbolOutline.Flatten(symbols).Select(x => (x.Symbol.Name, x.Depth)));
    }

    [Fact]
    public void Nest_flat_symbols_by_their_ranges()
    {
        var nested = SymbolOutline.Nest(new[] { S("f", 1, 3), S("A", 0, 10), S("g", 4, 8), S("B", 11, 20) });

        Assert.Equal(new[] { "A", "B" }, nested.Select(s => s.Name));
        Assert.Equal(new[] { "f", "g" }, nested[0].Children.Select(s => s.Name));
    }
}
