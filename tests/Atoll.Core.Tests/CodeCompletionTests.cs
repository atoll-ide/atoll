using System;
using System.Collections.Generic;
using System.Linq;
using Atoll.Core.Editing;
using Xunit;

namespace Atoll.Core.Tests;

public class SnippetParserTests
{
    [Fact]
    public void TabStops_InJumpOrder_ZeroLast()
    {
        var s = SnippetParser.Parse("for (let ${1:i} = 0; $1 < ${2:n}; $1++) {\n\t$0\n}", "\n", "  ", "    ");

        Assert.Equal("for (let i = 0; i < n; i++) {\n      \n  }", s.Text);
        Assert.Equal(new[] { 1, 2, 0 }, s.TabStops.Select(t => t.Index));
        Assert.Equal(new SnippetTabStop(1, 9, 1), s.TabStops[0]);
        Assert.Equal(new SnippetTabStop(2, 20, 1), s.TabStops[1]);
        Assert.Equal(s.Text.IndexOf("      \n", StringComparison.Ordinal) + 6, s.TabStops[2].Offset);
    }

    [Fact]
    public void NestedPlaceholders_Choices_Escapes()
    {
        var s = SnippetParser.Parse(@"${1:a${2:b}c} ${3|x,y|} \$x \} \\");
        Assert.Equal(@"abc x $x } \", s.Text);
        Assert.Equal(new SnippetTabStop(1, 0, 3), s.TabStops[0]);
        Assert.Equal(new SnippetTabStop(2, 1, 1), s.TabStops[1]);
        Assert.Equal(new SnippetTabStop(3, 4, 1), s.TabStops[2]);
    }

    [Fact]
    public void Variables_WithAndWithoutDefaults()
    {
        var vars = SnippetVariables.ForFile(@"C:\p\Main.ts", new DateTime(2026, 11, 13));
        var s = SnippetParser.Parse("$TM_FILENAME_BASE ${CURRENT_YEAR} ${NOPE:def} ${TM_FILENAME:${1:x}}", variables: vars);
        Assert.Equal("Main 2026 def Main.ts", s.Text);
        Assert.Empty(s.TabStops); // the default with $1 was not used
    }

    [Fact]
    public void LoneDollar_IsText()
    {
        Assert.Equal("cost $ 5 ${", SnippetParser.Parse("cost $ 5 ${").Text);
    }
}

public class CompletionRankingTests
{
    private static CodeCompletionItem Word(string label) => new(label, label, CodeCompletionKind.Word);

    private static CodeCompletionItem Server(string label, string? sortText = null, CodeCompletionKind kind = CodeCompletionKind.Variable) =>
        new(label, label, kind, SortText: sortText);

    [Fact]
    public void Words_AreOnlyAFallback_WhenNoServerItemMatches()
    {
        var items = new[] { Word("configPath"), Word("counter"), Server("console"),
            new CodeCompletionItem("cl", "class", CodeCompletionKind.Snippet, IsSnippet: true) };

        // The server knows something for "co": words go, the snippet does not match anyway.
        Assert.Equal(new[] { "console" }, CompletionRanking.Filter("co", items).Select(i => i.Label));

        // Nothing from the server for "cou": the words are there.
        Assert.Equal(new[] { "counter" }, CompletionRanking.Filter("cou", items).Select(i => i.Label));
    }

    [Fact]
    public void ContextWords_Stay_AndAPrefixMatchBeatsServerFuzzyMatches()
    {
        var context = new CodeCompletionItem("retryCount", "retryCount", CodeCompletionKind.ContextWord, "из data.json");
        var items = new[] { Server("return", kind: CodeCompletionKind.Keyword), Server("RCVALL_SOCKETLEVELONLY", kind: CodeCompletionKind.Constant),
            context, new CodeCompletionItem("return", "return", CodeCompletionKind.ContextWord), Word("retired") };

        var result = CompletionRanking.Filter("ret", items).Select(i => (i.Label, i.Kind)).ToList();

        Assert.Equal(new[]
        {
            ("return", CodeCompletionKind.Keyword), ("retryCount", CodeCompletionKind.ContextWord), ("RCVALL_SOCKETLEVELONLY", CodeCompletionKind.Constant),
        }, result);
    }

    [Fact]
    public void ServerKind_Text_IsNotTreatedAsAWord()
    {
        var items = new[] { Server("auto", kind: CodeCompletionKind.Text), Server("absolute", kind: CodeCompletionKind.Keyword) };
        Assert.Equal(2, CompletionRanking.Filter("a", items).Count);
    }

    [Fact]
    public void ServerOrder_BeatsTheAlphabet_AmongEqualMatches()
    {
        // TypeScript: locals "11", globals "15".
        var items = new[] { Server("console", "15"), Server("config", "11"), Server("const", "15") };
        // Same server key: the closer (shorter) match first.
        Assert.Equal(new[] { "config", "const", "console" }, CompletionRanking.Filter("con", items).Select(i => i.Label));
    }

    [Fact]
    public void RecentlyPicked_ComesFirst_WithinTheSameMatchQuality()
    {
        var items = new[] { Server("config", "11"), Server("console", "15"), Server("Container", "11") };
        var history = new CompletionHistory();
        history.Record(items[1]);

        var result = CompletionRanking.Filter("con", items, history: history).Select(i => i.Label).ToList();

        Assert.Equal(new[] { "console", "config", "Container" }, result); // exact-case prefix still beats "Container"
        history.Record(items[0]);
        Assert.Equal("config", CompletionRanking.Filter("con", items, history: history)[0].Label);
    }

    [Fact]
    public void SnippetsGoBetweenServerItemsAndWords()
    {
        var items = new[] { Word("format"), new CodeCompletionItem("for", "for ($1) {}", CodeCompletionKind.Snippet, IsSnippet: true) };
        Assert.Equal(new[] { "for", "format" }, CompletionRanking.Filter("fo", items).Select(i => i.Label));
    }

    [Fact]
    public void ExactCasePrefix_First_ThenAnyCase_ThenFuzzy()
    {
        var items = new[] { Word("getUserName"), Word("GetValue"), Word("getValue"), Word("gutter"), Word("other") };
        var result = CompletionRanking.Filter("getV", items).Select(i => i.Label).ToList();

        Assert.Equal("getValue", result[0]);
        Assert.Equal("GetValue", result[1]);
        Assert.DoesNotContain("other", result);
        Assert.DoesNotContain("gutter", result);
    }

    [Fact]
    public void FullyTypedWord_IsNotSuggested_ButSnippetIs()
    {
        var items = new[] { Word("log"), new CodeCompletionItem("log", "console.log($1)", CodeCompletionKind.Snippet, IsSnippet: true) };
        var result = CompletionRanking.Filter("log", items);
        Assert.Single(result);
        Assert.True(result[0].IsSnippet);
    }

    [Fact]
    public void Preselect_IsKeptOnTheItem()
    {
        Assert.True(new CodeCompletionItem("x", "x", CodeCompletionKind.Field, Preselect: true).Preselect);
    }

    [Fact]
    public void PlainWord_GivesWayToServerItem_WithSameLabel()
    {
        var items = new[] { Word("getValue"), new CodeCompletionItem("getValue", "getValue", CodeCompletionKind.Method) };
        var result = CompletionRanking.Filter("get", items);
        Assert.Single(result);
        Assert.Equal(CodeCompletionKind.Method, result[0].Kind);
    }

    [Fact]
    public void Duplicates_AreRemoved()
    {
        Assert.Single(CompletionRanking.Filter("ab", new[] { Word("abc"), Word("abc") }));
    }
}

public class WordCollectorTests
{
    [Fact]
    public void Collects_Identifiers_SkipsShortAndNumbers()
    {
        var words = new HashSet<string>();
        WordCollector.Collect("const userName = $item->get_value(42, a1b2c3); x = 12345;", words);
        Assert.Equal(new[] { "$item", "a1b2c3", "const", "get_value", "userName" }, words.OrderBy(w => w, StringComparer.Ordinal));
    }
}

public class LanguageIdsTests
{
    [Theory]
    [InlineData("a.tsx", "typescriptreact")]
    [InlineData(@"C:\x\index.PHP", "php")]
    [InlineData("Dockerfile", "dockerfile")]
    [InlineData("noext", "plaintext")]
    public void FromPath(string path, string expected) => Assert.Equal(expected, LanguageIds.FromPath(path));
}

public class ScopeContextTests
{
    [Fact]
    public void PhpFile_HtmlPart_And_PhpPart()
    {
        var html = ScopeContext.FromScopes(new[] { "text.html.php", "meta.tag.block.any.html" }, "php");
        Assert.Equal("html", html.Language);

        var php = ScopeContext.FromScopes(new[] { "text.html.php", "meta.embedded.block.php", "source.php", "variable.other.php" }, "php");
        Assert.Equal("php", php.Language);
        Assert.False(php.InString);
    }

    [Fact]
    public void ScriptInHtml_IsJavaScript_CommentAndStringDetected()
    {
        var js = ScopeContext.FromScopes(new[] { "text.html.basic", "meta.embedded.block.html", "source.js", "string.quoted.single.js" }, "html");
        Assert.Equal("javascript", js.Language);
        Assert.True(js.InString);

        var comment = ScopeContext.FromScopes(new[] { "source.ts", "comment.line.double-slash.ts" }, "typescript");
        Assert.True(comment.InComment);
    }

    [Fact]
    public void NoScopes_FileLanguage()
    {
        Assert.Equal(new ScopeContext("python", false, false), ScopeContext.FromScopes(Array.Empty<string>(), "python"));
    }
}

public class CompletionFilterTextTests
{
    [Fact]
    public void FilterText_IsWhatThePrefixMatches_LabelIsShown()
    {
        var media = new CodeCompletionItem("@media", "media", CodeCompletionKind.Keyword, FilterText: "media");
        var import = new CodeCompletionItem("@import", "import", CodeCompletionKind.Keyword, FilterText: "import");

        var result = CompletionRanking.Filter("me", new[] { media, import });

        Assert.Equal("@media", Assert.Single(result).Label);
        Assert.Equal("media", media.MatchText);
        Assert.Equal("x", new CodeCompletionItem("x", "x", CodeCompletionKind.Text).MatchText);
    }
}

