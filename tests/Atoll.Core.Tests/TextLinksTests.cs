using Atoll.Core.Editing;
using Xunit;

namespace Atoll.Core.Tests;

public class TextLinksTests
{
    [Fact]
    public void PlainTextIsOnePiece()
    {
        Assert.Equal(new[] { new TextPiece("no links here") }, TextLinks.Split("no links here"));
    }

    [Fact]
    public void BareUrlWithoutSentencePunctuation()
    {
        var pieces = TextLinks.Split("See https://example.com/docs/rename. Then accept.");
        Assert.Equal(new[]
        {
            new TextPiece("See "),
            new TextPiece("https://example.com/docs/rename", "https://example.com/docs/rename"),
            new TextPiece(". Then accept."),
        }, pieces);
    }

    [Fact]
    public void UrlInParentheses()
    {
        var pieces = TextLinks.Split("(details: https://example.com/a_b?x=1)");
        Assert.Equal("https://example.com/a_b?x=1", pieces[1].Url);
        Assert.Equal(")", pieces[2].Text);
    }

    [Fact]
    public void MarkdownLinkShowsItsText()
    {
        var pieces = TextLinks.Split("Read [the limits](https://example.com/limits) first");
        Assert.Equal(new[]
        {
            new TextPiece("Read "),
            new TextPiece("the limits", "https://example.com/limits"),
            new TextPiece(" first"),
        }, pieces);
    }

    [Fact]
    public void LinkAtTheStartAndEnd()
    {
        var pieces = TextLinks.Split("http://a.io and https://b.io");
        Assert.Equal(3, pieces.Count);
        Assert.Equal("http://a.io", pieces[0].Url);
        Assert.Equal("https://b.io", pieces[2].Url);
    }
}
