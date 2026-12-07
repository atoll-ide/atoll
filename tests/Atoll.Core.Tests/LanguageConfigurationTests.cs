using Atoll.Core.Editing;
using Atoll.Core.Languages;

namespace Atoll.Core.Tests;

public class LanguageConfigurationTests
{
    private static readonly LanguageConfiguration Ts = LanguageConfiguration.Parse("""
        {
          // comments and trailing commas, as in VS Code files
          "comments": { "lineComment": "//", "blockComment": [ "/*", "*/" ] },
          "brackets": [ [ "${", "}" ], [ "{", "}" ], [ "(", ")" ] ],
          "autoClosingPairs": [
            { "open": "{", "close": "}" },
            { "open": "(", "close": ")" },
            { "open": "'", "close": "'", "notIn": [ "string", "comment" ] },
            { "open": "/**", "close": " */", "notIn": [ "string" ] },
          ],
          "surroundingPairs": [ [ "(", ")" ], { "open": "<", "close": ">" } ],
          "autoCloseBefore": ";)",
          "onEnterRules": [
            {
              "beforeText": { "pattern": "^\\s*/\\*\\*(?!/)([^\\*]|\\*(?!/))*$" },
              "afterText": { "pattern": "^\\s*\\*/$" },
              "action": { "indent": "indentOutdent", "appendText": " * " }
            },
            { "beforeText": "^\\s*/\\*\\*(?!/)([^\\*]|\\*(?!/))*$", "action": { "indent": "none", "appendText": " * " } },
            { "beforeText": "^.*\\([^\\)]*$", "afterText": "^\\s*\\).*$", "action": { "indent": "indentOutdent", "appendText": "\t" } },
            { "beforeText": "^\\s*case .+:$", "action": { "indent": "indent" } },
            { "beforeText": "^\\s*return;$", "action": { "indent": "outdent" } },
            { "beforeText": "^(\\t|[ ])*[ ]\\*/\\s*$", "action": { "indent": "none", "removeText": 1 } },
            { "beforeText": "[a-\\w]", "action": { "indent": "indent" } } // not valid in .NET: skipped
          ]
        }
        """);

    [Fact]
    public void Parse_ReadsCommentsPairsAndRules()
    {
        Assert.Equal("//", Ts.LineComment);
        Assert.Equal(("/*", "*/"), Ts.BlockComment);
        Assert.Equal(3, Ts.Brackets.Count);
        Assert.Contains(Ts.AutoClosingPairs, p => p is { Open: "'", NotInString: true, NotInComment: true });
        Assert.Contains(("<", ">"), Ts.SurroundingPairs);
        Assert.Equal(";)", Ts.AutoCloseBefore);
        Assert.Equal(6, Ts.OnEnterRules.Count);
    }

    [Fact]
    public void Defaults_AsInVsCode_WhenPartsAreMissing()
    {
        var config = LanguageConfiguration.Parse("""{ "brackets": [ [ "{", "}" ] ] }""");

        Assert.Null(config.LineComment);
        Assert.Equal("{", Assert.Single(config.AutoClosingPairs).Open);   // brackets close themselves
        Assert.Equal(("{", "}"), Assert.Single(config.SurroundingPairs)); // closing pairs surround
        Assert.Equal(LanguageConfiguration.DefaultAutoCloseBefore, config.AutoCloseBefore);
    }

    [Fact]
    public void JavaScriptCharacterClass_WithDash_IsAccepted()
    {
        var config = LanguageConfiguration.Parse("""
            { "onEnterRules": [ { "beforeText": "<([_:\\w][_:\\w-.\\d]*)>$", "action": { "indent": "indent" } } ] }
            """);

        var rule = Assert.Single(config.OnEnterRules);
        Assert.Matches(rule.BeforeText, "<my-tag.x>");
    }

    [Fact]
    public void NotIn_StopsPairsInStringsAndComments()
    {
        Assert.Equal(TypeAction.InsertPair, TypingRules.OnType('\'', ' ', '\0', false, Ts));
        Assert.Equal(TypeAction.Default, TypingRules.OnType('\'', ' ', '\0', false, Ts, inString: true));
        Assert.Equal(TypeAction.Default, TypingRules.OnType('\'', ' ', '\0', false, Ts, inComment: true));
        // Brackets have no "notIn": closed everywhere.
        Assert.Equal(TypeAction.InsertPair, TypingRules.OnType('(', ' ', '\0', false, Ts, inString: true));
    }

    [Fact]
    public void AutoCloseBefore_ComesFromTheLanguage()
    {
        Assert.Equal(TypeAction.InsertPair, TypingRules.OnType('(', 'f', ';', false, Ts));
        Assert.Equal(TypeAction.Default, TypingRules.OnType('(', 'f', ',', false, Ts));
        Assert.Equal(TypeAction.InsertPair, TypingRules.OnType('(', 'f', ',', false)); // default config
    }

    [Fact]
    public void Quote_WithoutPairInLanguage_IsTypedAsIs()
    {
        Assert.Equal(TypeAction.Default, TypingRules.OnType('"', ' ', '\0', false, Ts));
        Assert.Equal(TypeAction.Default, TypingRules.OnType('[', ' ', '\0', false, Ts));
    }

    [Fact]
    public void Selection_IsWrapped_WithSurroundingPairs()
    {
        Assert.Equal(TypeAction.WrapSelection, TypingRules.OnType('<', 'a', 'b', true, Ts));
        Assert.Equal(">", TypingRules.SurroundingFor('<', Ts));
        Assert.Equal(TypeAction.Default, TypingRules.OnType('{', 'a', 'b', true, Ts));
    }

    [Fact]
    public void LongPair_IsClosed_WhenItsLastCharacterIsTyped()
    {
        Assert.Equal(" */", TypingRules.LongPairClose("  /*", '*', '\0', Ts));
        Assert.Null(TypingRules.LongPairClose("  /*", '*', '\0', Ts, inString: true));
        Assert.Null(TypingRules.LongPairClose("  /*", '*', 'x', Ts));
        Assert.Null(TypingRules.LongPairClose("  /", '*', '\0', Ts));
    }

    [Fact]
    public void LongPair_StartingWithALetter_MustStartAWord()
    {
        var python = LanguageConfiguration.Parse("""{ "autoClosingPairs": [ { "open": "f\"", "close": "\"" } ] }""");

        Assert.Equal("\"", TypingRules.LongPairClose("x = f", '"', '\0', python));
        Assert.Null(TypingRules.LongPairClose("elif", '"', '\0', python));
    }

    [Fact]
    public void Enter_InsideJsDoc_AddsStar_AndSplitsTheClosingMarker()
    {
        var split = TypingRules.OnEnter("  /**", " */", "\n", "  ", Ts);
        Assert.Equal("\n   * \n  ", split.Insert);
        Assert.Equal("\n   * ".Length, split.CaretOffset);
        Assert.Equal(0, split.RemoveAfter); // " */" keeps its space and lines up under " * "

        var open = TypingRules.OnEnter("/** Text", "", "\n", "  ", Ts);
        Assert.Equal("\n * ", open.Insert);
    }

    [Fact]
    public void Enter_RuleActions_IndentOutdentAndRemoveText()
    {
        Assert.Equal("\n    ", TypingRules.OnEnter("  case 1:", "", "\n", "  ", Ts).Insert);
        Assert.Equal("\n  ", TypingRules.OnEnter("    return;", "", "\n", "  ", Ts).Insert);
        Assert.Equal("\n  ", TypingRules.OnEnter("   */", "", "\n", "  ", Ts).Insert);

        // "\t" in appendText is one indentation step.
        var call = TypingRules.OnEnter("f(", ")", "\n", "    ", Ts);
        Assert.Equal("\n    \n", call.Insert);
    }

    [Fact]
    public void Enter_WithoutMatchingRule_UsesBracketsAndIncreaseIndentPattern()
    {
        var python = LanguageConfiguration.Parse("""
            { "brackets": [ [ "(", ")" ] ], "indentationRules": { "increaseIndentPattern": "^\\s*def .*:\\s*$" } }
            """);

        Assert.Equal("\n    ", TypingRules.OnEnter("def f():", "", "\n", "    ", python).Insert);
        Assert.Equal("\n    ", TypingRules.OnEnter("x = (", "", "\n", "    ", python).Insert);
        Assert.Equal("\n", TypingRules.OnEnter("x = {", "", "\n", "    ", python).Insert); // "{" is not a bracket here
    }
}

public class CommentRulesTests
{
    [Fact]
    public void Lines_AreCommented_AtTheSmallestIndentation_BlankLinesKept()
    {
        var result = CommentRules.ToggleLineComment(new[] { "    a();", "", "  if (x)" }, "//");

        Assert.Equal(new[] { "  //   a();", "", "  // if (x)" }, result);
    }

    [Fact]
    public void Lines_AreUncommented_WhenAllAreComments()
    {
        var result = CommentRules.ToggleLineComment(new[] { "  // a();", "  //b", "" }, "//");

        Assert.Equal(new[] { "  a();", "  b", "" }, result);
    }

    [Fact]
    public void Mixed_Lines_AreAllCommented()
    {
        var result = CommentRules.ToggleLineComment(new[] { "# a", "b" }, "#");

        Assert.Equal(new[] { "# # a", "# b" }, result);
    }

    [Fact]
    public void Block_IsWrapped_AndUnwrapped_KeepingOuterSpaces()
    {
        var wrapped = CommentRules.ToggleBlockComment("  <div>x</div>  ", "<!--", "-->");
        Assert.Equal("  <!-- <div>x</div> -->  ", wrapped);
        Assert.Equal("  <div>x</div>  ", CommentRules.ToggleBlockComment(wrapped, "<!--", "-->"));
        Assert.Equal("a", CommentRules.ToggleBlockComment("/*a*/", "/*", "*/"));
    }
}
