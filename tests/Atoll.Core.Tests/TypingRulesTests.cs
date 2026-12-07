using Atoll.Core.Editing;
using Xunit;

namespace Atoll.Core.Tests;

public class TypingRulesTests
{
    [Theory]
    [InlineData('(', '\0', '\0', TypeAction.InsertPair)]
    [InlineData('{', ' ', ' ', TypeAction.InsertPair)]
    [InlineData('[', 'a', ')', TypeAction.InsertPair)]
    [InlineData('(', ' ', 'f', TypeAction.Default)]      // before a word: no pair
    [InlineData(')', 'a', ')', TypeAction.Overtype)]
    [InlineData(']', 'a', ')', TypeAction.Default)]
    [InlineData('"', ' ', '\0', TypeAction.InsertPair)]
    [InlineData('"', 'a', '"', TypeAction.Overtype)]
    [InlineData('\'', 'n', 't', TypeAction.Default)]     // don't
    [InlineData('\'', 'n', '\0', TypeAction.Default)]    // it's at the end of a line
    [InlineData('"', '\\', '\0', TypeAction.Default)]    // escaped quote
    [InlineData('a', ' ', ' ', TypeAction.Default)]
    public void OnType_WithoutSelection(char typed, char prev, char next, TypeAction expected)
    {
        Assert.Equal(expected, TypingRules.OnType(typed, prev, next, hasSelection: false));
    }

    [Fact]
    public void OnType_WithSelection_WrapsBracketsAndQuotes_Only()
    {
        Assert.Equal(TypeAction.WrapSelection, TypingRules.OnType('(', 'a', 'b', hasSelection: true));
        Assert.Equal(TypeAction.WrapSelection, TypingRules.OnType('"', 'a', 'b', hasSelection: true));
        Assert.Equal(TypeAction.Default, TypingRules.OnType('x', 'a', 'b', hasSelection: true));
        Assert.Equal(TypeAction.Default, TypingRules.OnType(')', 'a', 'b', hasSelection: true));
    }

    [Theory]
    [InlineData('(', ')', true)]
    [InlineData('{', '}', true)]
    [InlineData('"', '"', true)]
    [InlineData('(', ']', false)]
    [InlineData('a', 'a', false)]
    public void DeletesPair(char prev, char next, bool expected)
    {
        Assert.Equal(expected, TypingRules.DeletesPair(prev, next));
    }

    [Fact]
    public void Enter_KeepsIndentation()
    {
        var edit = TypingRules.OnEnter("    var x = 1;", "", "\n", "    ");
        Assert.Equal("\n    ", edit.Insert);
        Assert.Equal(5, edit.CaretOffset);
        Assert.Equal(0, edit.RemoveAfter);
    }

    [Fact]
    public void Enter_AfterOpeningBracket_IndentsOneLevel()
    {
        var edit = TypingRules.OnEnter("\tif (x) {", "", "\r\n", "\t");
        Assert.Equal("\r\n\t\t", edit.Insert);
    }

    [Fact]
    public void Enter_BetweenBraces_PutsClosingBraceOnItsOwnLine()
    {
        var edit = TypingRules.OnEnter("  f() {", "}", "\n", "  ");
        Assert.Equal("\n    \n  ", edit.Insert);
        Assert.Equal(5, edit.CaretOffset); // end of the middle line
    }

    [Fact]
    public void Enter_RemovesSpacesAfterCaret()
    {
        var edit = TypingRules.OnEnter("  a,", "   b", "\n", "  ");
        Assert.Equal("\n  ", edit.Insert);
        Assert.Equal(3, edit.RemoveAfter);
    }

    [Theory]
    [InlineData("        ", "    ", "    ")]
    [InlineData("\t\t", "\t", "\t")]
    [InlineData("  ", "    ", "")]
    [InlineData("    x", "    ", null)]
    [InlineData("", "    ", null)]
    public void DedentBeforeCloser(string before, string unit, string? expected)
    {
        Assert.Equal(expected, TypingRules.DedentBeforeCloser(before, unit));
    }
}

public class IndentStyleTests
{
    [Fact]
    public void Detects_TwoSpaces()
    {
        var text = "a:\n  b:\n    c: 1\n  d: 2\n";
        Assert.Equal(new IndentStyle(false, 2), IndentStyle.Detect(text, IndentStyle.Default));
    }

    [Fact]
    public void Detects_FourSpaces_IgnoringBlockCommentStars()
    {
        var text = "/**\n * doc\n */\nclass A {\n    m() {\n        x();\n    }\n}\n";
        Assert.Equal(new IndentStyle(false, 4), IndentStyle.Detect(text, IndentStyle.Default));
    }

    [Fact]
    public void Detects_Tabs_WithCrLf()
    {
        var text = "func() {\r\n\tif x {\r\n\t\ty()\r\n\t}\r\n}\r\n";
        Assert.True(IndentStyle.Detect(text, IndentStyle.Default).UseTabs);
    }

    [Fact]
    public void NoIndentation_GivesFallback()
    {
        Assert.Equal(IndentStyle.Default, IndentStyle.Detect("a\nb\n\nc", IndentStyle.Default));
    }
}
