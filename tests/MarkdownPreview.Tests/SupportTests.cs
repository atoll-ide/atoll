using MarkdownPreview.Core;

namespace MarkdownPreview.Tests;

public class HtmlLiteTests
{
    [Fact]
    public void Tags_attributes_text_and_comments()
    {
        var tokens = HtmlLite.Tokenize("<a href=\"x.md\" title='T > 1'>Go &amp; see</a><!-- c --><br/>");

        Assert.Collection(tokens,
            t =>
            {
                Assert.Equal((HtmlTokenKind.Start, "a"), (t.Kind, t.Name));
                Assert.Equal("x.md", t.Attribute("href"));
                Assert.Equal("T > 1", t.Attribute("title"));
            },
            t => Assert.Equal((HtmlTokenKind.Text, "Go & see"), (t.Kind, t.Text)),
            t => Assert.Equal((HtmlTokenKind.End, "a"), (t.Kind, t.Name)),
            t => Assert.Equal(HtmlTokenKind.Comment, t.Kind),
            t => Assert.Equal((HtmlTokenKind.Start, "br", true), (t.Kind, t.Name, t.SelfClosing)));
    }

    [Fact]
    public void Not_a_tag_is_text()
    {
        var token = Assert.Single(HtmlLite.Tokenize("a < b and 1<2 <"));

        Assert.Equal(HtmlTokenKind.Text, token.Kind);
        Assert.Equal("a < b and 1<2 <", token.Text);
    }

    [Fact]
    public void Attribute_without_value_and_upper_case_names()
    {
        var token = Assert.Single(HtmlLite.Tokenize("<DETAILS Open>"));

        Assert.Equal("details", token.Name);
        Assert.True(token.Attributes.ContainsKey("open"));
    }

    [Theory]
    [InlineData("120", 120.0)]
    [InlineData("64px", 64.0)]
    [InlineData("50%", null)]
    [InlineData("", null)]
    public void Image_sizes(string value, double? expected)
    {
        Assert.Equal(expected, InlineBuilder.Size(value));
    }
}

public class LineMapTests
{
    private static List<PreviewBlock> Blocks(params (int Line, int End)[] spans) =>
        spans.Select(s => (PreviewBlock)new RuleBlock { Line = s.Line, EndLine = s.End }).ToList();

    [Fact]
    public void Line_starts_for_all_line_endings()
    {
        var starts = LineMap.LineStarts("a\r\nb\nc\rd");

        Assert.Equal(new[] { 0, 3, 5, 7 }, starts);
        Assert.Equal(1, LineMap.LineOf(starts, 4));
        Assert.Equal(3, LineMap.LineOf(starts, 8));
    }

    [Fact]
    public void Locate_finds_the_block_and_the_place_in_it()
    {
        var blocks = Blocks((0, 0), (2, 5), (7, 7));

        Assert.Equal((0, 0.0), LineMap.Locate(blocks, 0));
        Assert.Equal((1, 0.0), LineMap.Locate(blocks, 2));
        Assert.Equal((1, 0.5), LineMap.Locate(blocks, 4));
        Assert.Equal((1, 1.0), LineMap.Locate(blocks, 6.5)); // the blank line after the block
        Assert.Equal((2, 0.5), LineMap.Locate(blocks, 7.5));
        Assert.Equal((2, 1.0), LineMap.Locate(blocks, 100));
    }

    [Fact]
    public void Locate_uses_the_shift_of_reused_blocks()
    {
        var blocks = Blocks((0, 0), (2, 3));
        blocks[1].Shift = 3;

        Assert.Equal((0, 1.0), LineMap.Locate(blocks, 4));
        Assert.Equal((1, 0.5), LineMap.Locate(blocks, 6));
    }

    [Fact]
    public void Merge_keeps_unchanged_blocks_around_an_edit()
    {
        var before = MarkdownParser.Parse("# A\n\nOne\n\nTwo\n\nThree\n");
        var after = MarkdownParser.Parse("# A\n\nOne\n\nTwo changed\nand longer\n\nThree\n");

        Assert.Equal((2, 1), BlockMerge.Common(before, after));
        Assert.Equal(6, before[3].Line);
        Assert.Equal(7, after[3].Line);
    }

    [Fact]
    public void Merge_of_repeated_blocks_does_not_overlap()
    {
        var before = MarkdownParser.Parse("x\n\nx\n");
        var after = MarkdownParser.Parse("x\n\nx\n\nx\n");

        var (prefix, suffix) = BlockMerge.Common(before, after);
        Assert.Equal(2, prefix + suffix);
    }
}

public class LinkTargetTests
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "docs");

    [Fact]
    public void Relative_links_resolve_against_the_file_folder()
    {
        Assert.Equal(Path.Combine(Folder, "guide", "intro.md"), LinkTarget.LocalFile("guide/intro.md#setup", Folder));
        Assert.Equal(Path.Combine(Path.GetTempPath(), "my file.png"), LinkTarget.LocalFile("../my%20file.png?raw=1", Folder));
    }

    [Theory]
    [InlineData("https://example.com/a.md")]
    [InlineData("mailto:me@example.com")]
    [InlineData("vscode:extension/x")]
    [InlineData("javascript:alert(1)")]
    [InlineData("#anchor")]
    [InlineData("//cdn.example/x.png")]
    [InlineData("")]
    public void Addresses_and_other_schemes_are_not_files(string link)
    {
        Assert.Null(LinkTarget.LocalFile(link, Folder));
    }

    [Fact]
    public void Absolute_paths_and_file_uris()
    {
        var path = Path.Combine(Path.GetTempPath(), "x.md");

        Assert.Equal(path, LinkTarget.LocalFile(path, Folder));
        Assert.Equal(path, LinkTarget.LocalFile(new Uri(path).AbsoluteUri, Folder));
        Assert.Null(LinkTarget.LocalFile("x.md", null));
    }
}

public class HtmlExportTests
{
    [Fact]
    public void Scripts_of_the_file_cannot_run_in_the_exported_page()
    {
        var colors = new ExportColors("#000000", "#ffffff", "#888888", "#333333", "#111111", "#4493f8");

        var html = HtmlExport.Build("<script>alert(1)</script>" + Environment.NewLine + Environment.NewLine + "<img src=x onerror=alert(2)>", "x", colors);

        var csp = html.IndexOf("Content-Security-Policy", StringComparison.Ordinal);
        Assert.True(csp > 0 && csp < html.IndexOf("<script>", StringComparison.Ordinal), "the policy must come before the file's HTML");
        Assert.Contains("default-src 'none'", html);
        Assert.DoesNotContain("script-src", html); // scripts fall under default-src 'none'
    }

    [Fact]
    public void Page_has_title_colors_and_body()
    {
        var colors = new ExportColors("#101010", "#EEEEEE", "#999999", "#333333", "#202020", "#3574F0");
        var html = HtmlExport.Build("# Hello &amp; bye\n\n- [x] done\n\n| a |\n|---|\n| 1 |\n", "Notes & more", colors);

        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("<title>Notes &amp; more</title>", html);
        Assert.Contains("background: #101010", html);
        Assert.Contains("<h1 id=\"hello--bye\">", html);
        Assert.Contains("<table>", html);
        Assert.Contains("type=\"checkbox\"", html);
    }
}

public class ScriptTextTests
{
    [Theory]
    [InlineData("2", false, "₂")]
    [InlineData("2", true, "²")]
    [InlineData("n+1", true, "ⁿ⁺¹")]
    [InlineData("max", false, "ₘₐₓ")]
    [InlineData("TM", true, null)]
    [InlineData("", true, null)]
    public void Unicode_sub_and_superscripts(string text, bool superscript, string? expected)
    {
        Assert.Equal(expected, ScriptText.Convert(text, superscript));
    }
}
