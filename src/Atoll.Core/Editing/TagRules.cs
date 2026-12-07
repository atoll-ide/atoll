using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Atoll.Core.Editing;

/// <summary>
/// Closing tags while typing XML and HTML: after "&lt;Foo attr=\"1\"" the typed "&gt;" also inserts
/// "&lt;/Foo&gt;" behind the caret. Done by the editor itself (no language server needed, no delay).
/// </summary>
public static partial class TagRules
{
    /// <summary>Languages (at the caret: HTML inside PHP counts as html) that get closing tags.</summary>
    private static readonly HashSet<string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        "xml", "xsl", "html", "xhtml",
    };

    /// <summary>HTML elements without a closing tag.</summary>
    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    };

    /// <summary>How far back an opening tag is looked for (its attributes may take several lines).</summary>
    public const int MaxTagLength = 4000;

    // A name, then attributes: quoted values may hold anything (even ">"), an open quote does not match.
    [GeneratedRegex(@"^<([A-Za-z_][\w:.\-]*)(\s(?:""[^""]*""|'[^']*'|[^<>""'])*)?$")]
    private static partial Regex OpenTag();

    public static bool AppliesTo(string languageId) => Languages.Contains(languageId);

    /// <summary>
    /// The closing tag to insert after the caret when "&gt;" is typed, or null: not an opening tag
    /// (closing, self-closing, comment, "&lt;?xml"), inside an attribute value, an HTML void element,
    /// or the same closing tag is already right after the caret.
    /// </summary>
    /// <param name="textBefore">Text before the caret (the last <see cref="MaxTagLength"/> characters are enough).</param>
    /// <param name="textAfter">Text after the caret (its start is enough).</param>
    public static string? ClosingTagOnGreaterThan(string textBefore, string textAfter, string languageId)
    {
        if (!AppliesTo(languageId))
        {
            return null;
        }

        var start = textBefore.LastIndexOf('<');
        if (start < 0)
        {
            return null;
        }

        var tag = textBefore[start..];
        var match = OpenTag().Match(tag);
        if (!match.Success || tag.EndsWith('/'))
        {
            return null;
        }

        // An odd number of quotes: the ">" goes into an attribute value.
        if (Count(tag, '"') % 2 == 1 || Count(tag, '\'') % 2 == 1)
        {
            return null;
        }

        var name = match.Groups[1].Value;
        var isHtml = !languageId.Equals("xml", StringComparison.OrdinalIgnoreCase) && !languageId.Equals("xsl", StringComparison.OrdinalIgnoreCase);
        if (isHtml && VoidElements.Contains(name))
        {
            return null;
        }

        var closing = $"</{name}>";
        return textAfter.TrimStart().StartsWith(closing, isHtml ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            && !HasUnclosedSameTag(textBefore[..start], name)
            ? null
            : closing;
    }

    /// <summary>
    /// "&lt;a&gt;|&lt;/a&gt;" retyped: when another "&lt;a" is still open before, the closing tag after the caret
    /// belongs to it, so a new one is needed. A rough count over the text before is enough here.
    /// </summary>
    private static bool HasUnclosedSameTag(string before, string name)
    {
        var opened = Regex.Matches(before, $@"<{Regex.Escape(name)}(?:\s[^<>]*)?(?<!/)>").Count; // not "<a/>"
        var closed = Regex.Matches(before, $@"</{Regex.Escape(name)}\s*>").Count;
        return opened > closed;
    }

    private static int Count(string text, char c)
    {
        var count = 0;
        foreach (var x in text)
        {
            if (x == c)
            {
                count++;
            }
        }

        return count;
    }
}
