using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MarkdownPreview.Core;

public enum HtmlTokenKind
{
    Text,
    Start,
    End,
    Comment,
}

/// <summary>A piece of HTML: text (entities decoded), a start or end tag (lower-case name), or a comment.</summary>
public sealed record HtmlToken(HtmlTokenKind Kind, string Name, string Text, IReadOnlyDictionary<string, string> Attributes,
    bool SelfClosing)
{
    public string? Attribute(string name) => Attributes.TryGetValue(name, out var value) ? value : null;
}

/// <summary>
/// Splits the HTML found in Markdown (README files: &lt;p align="center"&gt;, &lt;img&gt;, &lt;br&gt;,
/// &lt;details&gt;, &lt;kbd&gt;...) into tokens. Not a browser: no styles or scripts, broken markup is read as text.
/// </summary>
public static partial class HtmlLite
{
    private static readonly IReadOnlyDictionary<string, string> NoAttributes = new Dictionary<string, string>();

    [GeneratedRegex("""([^\s=/>"']+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>"']+)))?""")]
    private static partial Regex AttributePattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static List<HtmlToken> Tokenize(string html)
    {
        var tokens = new List<HtmlToken>();
        var text = new StringBuilder();
        var i = 0;
        while (i < html.Length)
        {
            if (html[i] == '<')
            {
                if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
                {
                    var close = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    var end = close < 0 ? html.Length : close + 3;
                    FlushText();
                    tokens.Add(new HtmlToken(HtmlTokenKind.Comment, "", html[i..end], NoAttributes, false));
                    i = end;
                    continue;
                }

                if (TryReadTag(html, i, out var tag, out var next))
                {
                    FlushText();
                    tokens.Add(tag);
                    i = next;
                    continue;
                }
            }

            text.Append(html[i]);
            i++;
        }

        FlushText();
        return tokens;

        void FlushText()
        {
            if (text.Length > 0)
            {
                tokens.Add(new HtmlToken(HtmlTokenKind.Text, "", WebUtility.HtmlDecode(text.ToString()), NoAttributes, false));
                text.Clear();
            }
        }
    }

    /// <summary>Whitespace in HTML text collapses to one space.</summary>
    public static string CollapseWhitespace(string text) => Whitespace().Replace(text, " ");

    private static bool TryReadTag(string html, int start, out HtmlToken tag, out int next)
    {
        tag = null!;
        next = start;
        var i = start + 1;
        var isEnd = i < html.Length && html[i] == '/';
        if (isEnd)
        {
            i++;
        }

        if (i >= html.Length || !char.IsAsciiLetter(html[i]))
        {
            return false;
        }

        var nameStart = i;
        while (i < html.Length && (char.IsAsciiLetterOrDigit(html[i]) || html[i] == '-'))
        {
            i++;
        }

        var name = html[nameStart..i].ToLowerInvariant();

        // The end of the tag, skipping ">" inside quoted attribute values.
        var attributesStart = i;
        char quote = '\0';
        while (i < html.Length)
        {
            var c = html[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                break;
            }
            else if (c == '<')
            {
                return false; // "a < b <c" is text, not a tag
            }

            i++;
        }

        if (i >= html.Length)
        {
            return false;
        }

        var inside = html[attributesStart..i];
        var selfClosing = inside.TrimEnd().EndsWith('/');
        var attributes = isEnd ? NoAttributes : ReadAttributes(inside);
        tag = new HtmlToken(isEnd ? HtmlTokenKind.End : HtmlTokenKind.Start, name, html[start..(i + 1)], attributes, selfClosing);
        next = i + 1;
        return true;
    }

    private static IReadOnlyDictionary<string, string> ReadAttributes(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim() == "/")
        {
            return NoAttributes;
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in AttributePattern().Matches(text))
        {
            var value = match.Groups[2].Success ? match.Groups[2].Value
                : match.Groups[3].Success ? match.Groups[3].Value
                : match.Groups[4].Value;
            result.TryAdd(match.Groups[1].Value, WebUtility.HtmlDecode(value));
        }

        return result;
    }
}
