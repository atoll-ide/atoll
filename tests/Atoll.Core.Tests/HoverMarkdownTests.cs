using Atoll.Core.Editing;

namespace Atoll.Core.Tests;

public class HoverMarkdownTests
{
    [Fact]
    public void TypeScriptHover_CodeBlock_Rule_AndDocs()
    {
        var blocks = HoverMarkdown.Parse("```typescript\nfunction fetch(input: string): Promise<Response>\n```\n---\nStarts a **request**.\n\n*@param* `input` — the URL");

        var code = Assert.IsType<MarkdownCode>(blocks[0]);
        Assert.Equal("typescript", code.Language);
        Assert.Equal("function fetch(input: string): Promise<Response>", code.Text);
        Assert.IsType<MarkdownRule>(blocks[1]);

        var text = Assert.IsType<MarkdownParagraph>(blocks[2]);
        Assert.Equal(new[] { "Starts a ", "request", "." }, text.Runs.Select(r => r.Text));
        Assert.True(text.Runs[1].Bold);

        var param = Assert.IsType<MarkdownParagraph>(blocks[3]);
        Assert.True(param.Runs[0].Italic);
        Assert.Equal("@param", param.Runs[0].Text);
        Assert.Contains(param.Runs, r => r is { Code: true, Text: "input" });
    }

    [Fact]
    public void Paragraph_LinesJoin_BlankLineSeparates_ListItemsAreBullets()
    {
        var blocks = HoverMarkdown.Parse("first line\nsecond line\n\n- item one\n- item two");

        Assert.Equal("first line second line", Text(blocks[0]));
        Assert.True(((MarkdownParagraph)blocks[1]).Bullet);
        Assert.Equal("item two", Text(blocks[2]));
    }

    [Fact]
    public void Links_Escapes_Entities_AndSnakeCase()
    {
        var runs = HoverMarkdown.ParseInline(@"See [docs](https://x.y) \*not italic\* a&lt;b my_var_name");

        Assert.Equal("See docs *not italic* a<b my_var_name", string.Concat(runs.Select(r => r.Text)));
        Assert.DoesNotContain(runs, r => r.Italic);
    }

    [Fact]
    public void Images_AreLeftOut_LinksKeepTheirAddress_OnlyWebOnes()
    {
        var runs = HoverMarkdown.ParseInline("![Baseline icon](data:image/svg+xml;base64,AAA) Widely available [MDN Reference](https://developer.mozilla.org/x \"title\") [local](file:///c:/x) <https://json.org>");

        Assert.Equal(" Widely available MDN Reference local https://json.org", string.Concat(runs.Select(r => r.Text)));
        Assert.Contains(runs, r => r is { Text: "MDN Reference", Link: "https://developer.mozilla.org/x" });
        Assert.Contains(runs, r => r is { Text: "local", Link: null });
        Assert.Contains(runs, r => r is { Text: "https://json.org", Link: "https://json.org" });
    }

    [Fact]
    public void UnderscoreItalic_AroundTags_AsIntelephenseWritesThem()
    {
        var runs = HoverMarkdown.ParseInline("_@param_ `string $name` and my_var_name");

        Assert.Equal("@param string $name and my_var_name", string.Concat(runs.Select(r => r.Text)).Replace("  ", " "));
        Assert.True(runs[0] is { Text: "@param", Italic: true });
        Assert.Contains(runs, r => r is { Code: true, Italic: false });
    }

    [Fact]
    public void BareAddresses_BecomeLinks_WithoutTrailingPunctuation()
    {
        var runs = HoverMarkdown.ParseInline("MDN Reference: https://developer.mozilla.org/docs/Web/CSS/@media. Done");

        Assert.Contains(runs, r => r is { Link: "https://developer.mozilla.org/docs/Web/CSS/@media", Text: "https://developer.mozilla.org/docs/Web/CSS/@media" });
        Assert.Equal("MDN Reference: https://developer.mozilla.org/docs/Web/CSS/@media. Done", string.Concat(runs.Select(r => r.Text)));
    }

    [Fact]
    public void Headings_AndRulesAtTheEdges()
    {
        var blocks = HoverMarkdown.Parse("---\n# Title\ntext\n---");

        Assert.Equal(2, blocks.Count);
        Assert.True(((MarkdownParagraph)blocks[0]).Heading);
    }

    [Fact]
    public void UnclosedFence_TakesTheRest()
    {
        var code = Assert.IsType<MarkdownCode>(Assert.Single(HoverMarkdown.Parse("```\nlet a = 1;\nlet b = 2;")));
        Assert.Equal("let a = 1;\nlet b = 2;", code.Text);
    }

    [Fact]
    public void Numbered_and_nested_items_keep_their_number_and_depth()
    {
        var blocks = HoverMarkdown.Parse("1. first\n   still first\n2) second\n  - nested\n    - deeper\n- top");

        var first = Assert.IsType<MarkdownParagraph>(blocks[0]);
        Assert.Equal("1.", first.Marker);
        Assert.Equal("first still first", Text(first));
        Assert.Equal("2)", ((MarkdownParagraph)blocks[1]).Marker);
        Assert.Equal((true, 1), (((MarkdownParagraph)blocks[2]).Bullet, ((MarkdownParagraph)blocks[2]).Indent));
        Assert.Equal(2, ((MarkdownParagraph)blocks[3]).Indent);
        Assert.Equal((true, 0, (string?)null), (((MarkdownParagraph)blocks[4]).Bullet, ((MarkdownParagraph)blocks[4]).Indent, ((MarkdownParagraph)blocks[4]).Marker));
    }

    [Fact]
    public void A_year_or_a_version_at_the_start_of_a_line_is_not_a_list()
    {
        var blocks = HoverMarkdown.Parse("2026.11 release\n10.5 is the version");

        Assert.Null(((MarkdownParagraph)Assert.Single(blocks)).Marker);
    }

    [Fact]
    public void Links_to_local_files_only_when_asked()
    {
        const string text = "See [README.md](D:/IDE/README.md#L3), [a](file:///C:/p/a%20b.cs), [rel](src/a.cs) and [web](https://x.org).";

        var plain = HoverMarkdown.ParseInline(text);
        var local = HoverMarkdown.ParseInline(text, localLinks: true);

        Assert.Equal([null, null, null, "https://x.org"], plain.Where(r => r.Text is "README.md" or "a" or "rel" or "web").Select(r => r.Link));
        Assert.Equal(["D:/IDE/README.md#L3", "C:/p/a b.cs", null, "https://x.org"], local.Where(r => r.Text is "README.md" or "a" or "rel" or "web").Select(r => r.Link));
        Assert.Null(HoverMarkdown.LocalLink("javascript:alert(1)"));
        Assert.Null(HoverMarkdown.LocalLink("//server/share"));
        Assert.Equal(@"D:\p\a.cs", HoverMarkdown.LocalLink(@"D:\p\a.cs"));
    }

    private static string Text(MarkdownBlock block) => string.Concat(((MarkdownParagraph)block).Runs.Select(r => r.Text));
}
