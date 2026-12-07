using MarkdownPreview.Core;

namespace MarkdownPreview.Tests;

public class MarkdownParserTests
{
    private static string Plain(IReadOnlyList<InlineItem> items) =>
        string.Concat(items.Select(i => i switch
        {
            TextItem t => t.Text,
            BreakItem => "\n",
            ImageItem img => $"[img:{img.Source}]",
            _ => "",
        }));

    [Fact]
    public void Headings_paragraphs_and_lines()
    {
        var blocks = MarkdownParser.Parse("# Title\n\nFirst line\nsecond line\n\n## Sub section\n");

        Assert.Collection(blocks,
            b =>
            {
                var h = Assert.IsType<HeadingBlock>(b);
                Assert.Equal(1, h.Level);
                Assert.Equal("Title", Plain(h.Inlines));
                Assert.Equal("title", h.Id);
                Assert.Equal(0, h.Line);
            },
            b =>
            {
                var p = Assert.IsType<ParagraphBlock>(b);
                Assert.Equal("First line second line", Plain(p.Inlines));
                Assert.Equal(2, p.Line);
                Assert.Equal(3, p.EndLine);
            },
            b =>
            {
                var h = Assert.IsType<HeadingBlock>(b);
                Assert.Equal("sub-section", h.Id);
                Assert.Equal(5, h.Line);
            });
    }

    [Fact]
    public void Source_is_the_text_of_the_lines_of_a_block()
    {
        var blocks = MarkdownParser.Parse("# A\r\n\r\nText\r\nmore\r\n\r\n- x\r\n");

        Assert.Equal("# A\r\n", blocks[0].Source);
        Assert.Equal("Text\r\nmore\r\n", blocks[1].Source);
        Assert.Equal("- x\r\n", blocks[2].Source);
    }

    [Fact]
    public void Emphasis_code_strikethrough_and_links()
    {
        var p = Assert.IsType<ParagraphBlock>(Assert.Single(
            MarkdownParser.Parse("**bold** *it* `code` ~~gone~~ [site](https://example.com) <https://a.b>")));

        var texts = p.Inlines.OfType<TextItem>().ToList();
        Assert.Contains(texts, t => t.Text == "bold" && t.Style == SpanStyle.Bold);
        Assert.Contains(texts, t => t.Text == "it" && t.Style == SpanStyle.Italic);
        Assert.Contains(texts, t => t.Text == "code" && t.Style == SpanStyle.Code);
        Assert.Contains(texts, t => t.Text == "gone" && t.Style == SpanStyle.Strike);
        Assert.Contains(texts, t => t.Text == "site" && t.Link == "https://example.com");
        Assert.Contains(texts, t => t.Text == "https://a.b" && t.Link == "https://a.b");
    }

    [Fact]
    public void Single_tilde_is_not_subscript()
    {
        var p = Assert.IsType<ParagraphBlock>(Assert.Single(MarkdownParser.Parse("~/folder and ~x~")));

        Assert.Equal("~/folder and ~x~", Plain(p.Inlines));
    }

    [Fact]
    public void Fenced_code_keeps_language_and_text()
    {
        var code = Assert.IsType<CodeBlockItem>(Assert.Single(MarkdownParser.Parse("```ts\nconst a = 1;\n  b();\n```\n")));

        Assert.Equal("ts", code.Language);
        Assert.Equal("const a = 1;\n  b();", code.Text);
        Assert.Equal(0, code.Line);
        Assert.Equal(3, code.EndLine);
    }

    [Fact]
    public void Lists_tasks_and_nesting()
    {
        var list = Assert.IsType<ListBlockItem>(Assert.Single(MarkdownParser.Parse("3. one\n4. two\n   - [x] done\n   - [ ] todo\n")));

        Assert.True(list.Ordered);
        Assert.Equal(3, list.Start);
        Assert.Equal(2, list.Items.Count);
        Assert.Null(list.Items[0].Task);

        var nested = Assert.IsType<ListBlockItem>(list.Items[1].Children[1]);
        Assert.False(nested.Ordered);
        Assert.Equal(new bool?[] { true, false }, nested.Items.Select(i => i.Task));
        Assert.Equal("done", Plain(((ParagraphBlock)nested.Items[0].Children[0]).Inlines));
        Assert.Equal(3, nested.Items[1].Line);
    }

    [Fact]
    public void Pipe_table_with_alignment()
    {
        var table = Assert.IsType<TableBlockItem>(Assert.Single(
            MarkdownParser.Parse("| Name | Size |\n|:-----|-----:|\n| a.txt | **10** |\n| b |\n")));

        Assert.Equal(new[] { TextAlign.Left, TextAlign.Right }, table.Columns);
        Assert.Equal(3, table.Rows.Count);
        Assert.True(table.Rows[0].IsHeader);
        Assert.Equal("Size", Plain(table.Rows[0].Cells[1]));
        Assert.Equal(SpanStyle.Bold, Assert.IsType<TextItem>(Assert.Single(table.Rows[1].Cells[1])).Style);
        Assert.False(table.Rows[2].IsHeader);
    }

    [Fact]
    public void Quotes_and_github_alerts()
    {
        var blocks = MarkdownParser.Parse("> plain\n\n> [!WARNING]\n> Careful\n");

        var plain = Assert.IsType<QuoteBlockItem>(blocks[0]);
        Assert.Null(plain.Alert);
        Assert.Equal("plain", Plain(((ParagraphBlock)plain.Children[0]).Inlines));

        var alert = Assert.IsType<QuoteBlockItem>(blocks[1]);
        Assert.Equal("WARNING", alert.Alert);
        Assert.Equal("Careful", Plain(((ParagraphBlock)Assert.Single(alert.Children)).Inlines));
    }

    [Fact]
    public void Front_matter_is_shown_as_yaml_code()
    {
        var blocks = MarkdownParser.Parse("---\ntitle: Hi\n---\n\n# Hi\n");

        var yaml = Assert.IsType<CodeBlockItem>(blocks[0]);
        Assert.Equal("yaml", yaml.Language);
        Assert.Contains("title: Hi", yaml.Text);
        Assert.IsType<HeadingBlock>(blocks[1]);
    }

    [Fact]
    public void Rule_and_link_reference_definitions()
    {
        var blocks = MarkdownParser.Parse("See [docs][d]\n\n---\n\n[d]: https://docs.example\n");

        Assert.Equal(2, blocks.Count);
        var p = Assert.IsType<ParagraphBlock>(blocks[0]);
        Assert.Contains(p.Inlines.OfType<TextItem>(), t => t.Text == "docs" && t.Link == "https://docs.example");
        Assert.IsType<RuleBlock>(blocks[1]);
    }

    [Fact]
    public void Markdown_and_html_images()
    {
        var p = Assert.IsType<ParagraphBlock>(Assert.Single(
            MarkdownParser.Parse("![Logo](img/logo.png) <img src=\"a.png\" width=\"120\" alt=\"A\">")));

        var images = p.Inlines.OfType<ImageItem>().ToList();
        Assert.Equal(2, images.Count);
        Assert.Equal(("img/logo.png", "Logo"), (images[0].Source, images[0].Alt));
        Assert.Equal(("a.png", "A", (double?)120), (images[1].Source, images[1].Alt, images[1].Width));
    }

    [Fact]
    public void Linked_badge_keeps_the_link()
    {
        var p = Assert.IsType<ParagraphBlock>(Assert.Single(
            MarkdownParser.Parse("[![build](https://ci/badge.svg)](https://ci/run)")));

        var image = Assert.IsType<ImageItem>(Assert.Single(p.Inlines));
        Assert.Equal("https://ci/run", image.Link);
    }

    [Fact]
    public void Inline_html_tags_style_the_text()
    {
        var p = Assert.IsType<ParagraphBlock>(Assert.Single(
            MarkdownParser.Parse("Press <kbd>Ctrl</kbd>+<kbd>S</kbd>, H<sub>2</sub>O, x<sup>2</sup><br>next <b>bold</b>")));

        var texts = p.Inlines.OfType<TextItem>().ToList();
        Assert.Contains(texts, t => t.Text == "Ctrl" && t.Style == SpanStyle.Kbd);
        Assert.Contains(texts, t => t.Text == "S" && t.Style == SpanStyle.Kbd);
        Assert.Contains(texts, t => t.Text == "2" && t.Style == SpanStyle.Sub);
        Assert.Contains(texts, t => t.Text == "2" && t.Style == SpanStyle.Sup);
        Assert.Contains(texts, t => t.Text == "bold" && t.Style == SpanStyle.Bold);
        Assert.Contains(p.Inlines, i => i is BreakItem);
    }

    [Fact]
    public void Centered_html_block_like_a_readme_header()
    {
        var blocks = MarkdownParser.Parse(
            "<p align=\"center\">\n  <img src=\"logo.png\" width=\"80\">\n</p>\n<h1 align=\"center\">My <i>tool</i></h1>\n\n<!-- hidden -->\n\nText\n");

        Assert.Collection(blocks,
            b =>
            {
                var p = Assert.IsType<ParagraphBlock>(b);
                Assert.Equal(TextAlign.Center, p.Align);
                Assert.Equal("logo.png", Assert.IsType<ImageItem>(Assert.Single(p.Inlines)).Source);
            },
            b =>
            {
                var h = Assert.IsType<HeadingBlock>(b);
                Assert.Equal(1, h.Level);
                Assert.Equal(TextAlign.Center, h.Align);
                Assert.Equal("My tool", Plain(h.Inlines));
            },
            b => Assert.Equal("Text", Plain(Assert.IsType<ParagraphBlock>(b).Inlines)));
    }

    [Fact]
    public void Details_groups_the_markdown_up_to_its_end_tag()
    {
        var text = "<details>\n<summary>More <b>info</b></summary>\n\n- one\n- two\n\nText\n\n</details>\n\nAfter\n";
        var blocks = MarkdownParser.Parse(text);

        Assert.Equal(2, blocks.Count);
        var details = Assert.IsType<DetailsBlock>(blocks[0]);
        Assert.False(details.IsOpen);
        Assert.Equal("More info", Plain(details.Summary));
        Assert.Equal(2, details.Children.Count);
        Assert.IsType<ListBlockItem>(details.Children[0]);
        Assert.Equal(0, details.Line);
        Assert.Equal(8, details.EndLine);
        Assert.Equal(string.Join("", text.Split('\n').Take(9).Select(l => l + "\n")), details.Source);
        Assert.Equal("After", Plain(Assert.IsType<ParagraphBlock>(blocks[1]).Inlines));
    }

    [Fact]
    public void Details_in_one_html_block_and_open_attribute()
    {
        var details = Assert.IsType<DetailsBlock>(Assert.Single(
            MarkdownParser.Parse("<details open><summary>S</summary>Inside <code>x</code></details>\n")));

        Assert.True(details.IsOpen);
        Assert.Equal("S", Plain(details.Summary));
        var p = Assert.IsType<ParagraphBlock>(Assert.Single(details.Children));
        Assert.Equal("Inside x", Plain(p.Inlines));
    }

    [Fact]
    public void Unclosed_details_runs_to_the_end()
    {
        var blocks = MarkdownParser.Parse("<details>\n<summary>S</summary>\n\nA\n\nB\n");

        var details = Assert.IsType<DetailsBlock>(Assert.Single(blocks));
        Assert.Equal(2, details.Children.Count);
        Assert.Equal(5, details.EndLine);
    }

    [Fact]
    public void Empty_text()
    {
        Assert.Empty(MarkdownParser.Parse(""));
        Assert.Empty(MarkdownParser.Parse("\n\n   \n"));
    }
}
