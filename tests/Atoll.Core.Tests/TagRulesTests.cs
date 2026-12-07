using Atoll.Core.Editing;

namespace Atoll.Core.Tests;

public class TagRulesTests
{
    [Theory]
    [InlineData("<Foo", "", "xml", "</Foo>")]
    [InlineData("<root>\n  <ns:Item a=\"1\"\n        b='x > y'", "", "xml", "</ns:Item>")]
    [InlineData("<div class=\"a\"", "\n</body>", "html", "</div>")]
    [InlineData("<Foo/", "", "xml", null)]
    [InlineData("</Foo", "", "xml", null)]
    [InlineData("<?xml version=\"1.0\"?", "", "xml", null)]
    [InlineData("<!-- note", "", "xml", null)]
    [InlineData("<a href=\"x", "", "html", null)]
    [InlineData("<br", "", "html", null)]
    [InlineData("<IMG src=\"a.png\"", "", "html", null)]
    [InlineData("<br", "", "xml", "</br>")]
    [InlineData("a < b", "", "html", null)]
    [InlineData("<Foo", "", "typescript", null)]
    [InlineData("plain text", "", "xml", null)]
    public void Closing_tag_on_greater_than(string before, string after, string language, string? expected)
    {
        Assert.Equal(expected, TagRules.ClosingTagOnGreaterThan(before, after, language));
    }

    [Fact]
    public void Already_closed_right_after_the_caret()
    {
        Assert.Null(TagRules.ClosingTagOnGreaterThan("<p", "</p>", "html"));
        Assert.Null(TagRules.ClosingTagOnGreaterThan("<Foo", "  </Foo>", "xml"));
    }

    [Fact]
    public void Nested_same_tag_still_gets_its_own_closing_tag()
    {
        // "<div><div" + ">" with "</div>" after: the one after closes the outer div.
        Assert.Equal("</div>", TagRules.ClosingTagOnGreaterThan("<div><div", "</div>", "html"));
        Assert.Null(TagRules.ClosingTagOnGreaterThan("<div/><div", "</div>", "html"));
    }
}
