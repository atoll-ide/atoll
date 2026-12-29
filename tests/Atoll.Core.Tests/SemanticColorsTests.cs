using Atoll.Core.Editing;
using Atoll.Core.Settings;

namespace Atoll.Core.Tests;

public class SemanticColorsTests
{
    private static TextMarks<string> Marks(params (int, int, string)[] marks)
    {
        var result = new TextMarks<string>();
        result.Replace(marks.ToList());
        return result;
    }

    private static string Text(TextMarks<string> marks) =>
        string.Join(' ', Enumerable.Range(0, marks.Count).Select(i => $"{marks[i].Start}+{marks[i].Length}{marks[i].Value}"));

    [Theory]
    [InlineData(0, 0, 2, true, "4+3a 7+3b 14+1c")] // before all
    [InlineData(5, 0, 1, true, "2+4a 6+3b 13+1c")] // between two that touch: typed at the end of the first
    [InlineData(5, 0, 1, false, "2+3a 6+3b 13+1c")] // a space there belongs to neither
    [InlineData(3, 0, 2, true, "2+5a 7+3b 14+1c")] // inside a name
    [InlineData(3, 0, 1, false, "6+3b 13+1c")] // a dot inside a name: not a name any more
    [InlineData(3, 1, 0, true, "2+2a 4+3b 11+1c")] // a letter deleted
    [InlineData(2, 3, 0, true, "2+3b 9+1c")] // a whole name deleted
    [InlineData(4, 3, 1, true, "10+1c")] // over the border of two
    [InlineData(14, 0, 5, true, "2+3a 5+3b 12+1c")] // after all
    public void Marks_follow_an_edit(int offset, int removed, int inserted, bool joins, string expected)
    {
        var marks = Marks((2, 3, "a"), (5, 3, "b"), (12, 1, "c"));
        marks.Edit(offset, removed, inserted, joins);
        Assert.Equal(expected, Text(marks));
    }

    [Fact]
    public void A_mark_without_length_stays_moves_or_goes()
    {
        var marks = Marks((4, 0, "h"));
        marks.Edit(4, 0, 1, joins: true);
        Assert.Equal("4+0h", Text(marks));
        marks.Edit(1, 0, 3, joins: true);
        Assert.Equal("7+0h", Text(marks));
        marks.Edit(5, 4, 0, joins: true);
        Assert.Equal("", Text(marks));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 0)]
    [InlineData(5, 1)]
    [InlineData(8, 2)]
    [InlineData(13, 3)]
    public void The_first_mark_from_an_offset(int offset, int index) =>
        Assert.Equal(index, Marks((2, 3, "a"), (5, 3, "b"), (12, 1, "c")).IndexFrom(offset));

    [Fact]
    public void The_same_marks_again_change_nothing()
    {
        var marks = Marks((2, 3, "a"));
        Assert.False(marks.Replace([(2, 3, "a")]));
        Assert.True(marks.Replace([(2, 3, "b")]));
        Assert.True(marks.Replace([]));
    }

    [Theory]
    [InlineData("100, x", true)]
    [InlineData("-1)", true)]
    [InlineData("-x)", false)]
    [InlineData(".5)", true)]
    [InlineData("\"a\")", true)]
    [InlineData("f'{x}'", true)]
    [InlineData("$@\"a\"", true)]
    [InlineData("true)", true)]
    [InlineData("trueish)", false)]
    [InlineData("None", true)]
    [InlineData("width)", false)]
    [InlineData("[1, 2]", false)]
    [InlineData("", false)]
    public void Literals_among_arguments(string argument, bool literal) => Assert.Equal(literal, InlayHints.IsLiteral(argument));

    [Fact]
    public void Long_labels_are_cut() =>
        Assert.Equal((InlayHints.MaxLabel, "a b"), (InlayHints.Shorten(new string('x', 200)).Length, InlayHints.Shorten(" a\r\nb ")));

    [Fact]
    public void Kinds_are_the_same_object_and_only_names()
    {
        Assert.Same(SemanticKind.Of("class", ["static", "declaration"]), SemanticKind.Of("recordClass", ["declaration", "static"]));
        Assert.Equal("variable.other.constant", SemanticKind.Of("constant", [])!.Scopes[0]);
        Assert.Equal("property", SemanticKind.Of("field", [])!.Type);
        Assert.Null(SemanticKind.Of("keyword", []));
        Assert.Null(SemanticKind.Of("punctuation", []));
        Assert.Null(SemanticKind.Of("type", ["deduced"])); // auto in C++
    }

    [Fact]
    public void The_most_specific_semantic_rule_wins()
    {
        TokenRule[] rules =
        [
            new("variable.readonly", "#000001"), new("variable", "#000002", "italic"), new("*.static", "#000003"),
            new("variable:python", "#000004"), new("parameter.declaration", "#000005"),
        ];
        Assert.Equal(("#000001", "italic"), SemanticRules.Find(rules, SemanticKind.Of("variable", ["readonly"])!, "typescript"));
        Assert.Equal("#000004", SemanticRules.Find(rules, SemanticKind.Of("variable", [])!, "python").Foreground);
        Assert.Equal("#000003", SemanticRules.Find(rules, SemanticKind.Of("class", ["static"])!, null).Foreground);
        Assert.Null(SemanticRules.Find(rules, SemanticKind.Of("parameter", [])!, null).Foreground);
    }

    [Fact]
    public void A_theme_brings_its_semantic_colors()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, """
            { "type": "dark", "semanticHighlighting": true, "colors": { "editor.background": "#000000" },
              "tokenColors": [ { "scope": "variable", "settings": { "foreground": "#111111" } } ],
              "semanticTokenColors": { "parameter": "#FF0000", "variable.readonly": { "foreground": "#FFFFFF80", "bold": true }, "class": { "italic": false } } }
            """);
        try
        {
            var file = VsCodeTheme.Load(path).ToThemeFile("t");
            Assert.True(file.SemanticHighlighting);
            Assert.Equal([new("parameter", "#FF0000"), new("variable.readonly", "#808080", "bold")], file.SemanticColors!);
            var changed = SemanticRules.Recolor(file.SemanticColors!, SyntaxGroup.Parameter, "#00FF00");
            Assert.Equal(["#00FF00", "#808080"], changed.Select(r => r.Foreground));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
