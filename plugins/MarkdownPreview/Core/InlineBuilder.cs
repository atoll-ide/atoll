using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MarkdownPreview.Core;

/// <summary>
/// Collects the pieces of one paragraph: text with the current style and link, images, line breaks.
/// Markdown emphasis and inline HTML tags (&lt;b&gt;, &lt;kbd&gt;, &lt;a href&gt;...) both open and close styles here,
/// so "&lt;kbd&gt;Ctrl&lt;/kbd&gt;" works although Markdig gives the tags and the text as separate pieces.
/// </summary>
public sealed class InlineBuilder
{
    private static readonly Dictionary<string, SpanStyle> TagStyles = new(StringComparer.Ordinal)
    {
        ["b"] = SpanStyle.Bold, ["strong"] = SpanStyle.Bold,
        ["i"] = SpanStyle.Italic, ["em"] = SpanStyle.Italic, ["cite"] = SpanStyle.Italic,
        ["s"] = SpanStyle.Strike, ["del"] = SpanStyle.Strike, ["strike"] = SpanStyle.Strike,
        ["code"] = SpanStyle.Code, ["tt"] = SpanStyle.Code, ["samp"] = SpanStyle.Code, ["var"] = SpanStyle.Italic,
        ["sub"] = SpanStyle.Sub, ["sup"] = SpanStyle.Sup, ["kbd"] = SpanStyle.Kbd, ["mark"] = SpanStyle.Mark,
    };

    private readonly List<InlineItem> _items = new();
    private readonly Dictionary<SpanStyle, int> _open = new();
    private readonly List<string> _links = new();

    public SpanStyle Style
    {
        get
        {
            var style = SpanStyle.None;
            foreach (var (flag, count) in _open)
            {
                if (count > 0)
                {
                    style |= flag;
                }
            }

            return style;
        }
    }

    public string? Link => _links.Count > 0 ? _links[^1] : null;

    public bool IsEmpty => _items.Count == 0;

    public void Text(string text, SpanStyle extra = SpanStyle.None)
    {
        if (text.Length == 0)
        {
            return;
        }

        var style = Style | extra;
        var link = Link;
        if (_items.Count > 0 && _items[^1] is TextItem last && last.Style == style && last.Link == link)
        {
            _items[^1] = last with { Text = last.Text + text };
        }
        else
        {
            _items.Add(new TextItem(text, style, link));
        }
    }

    public void Break() => _items.Add(BreakItem.Instance);

    public void Image(string source, string alt, double? width = null, double? height = null) =>
        _items.Add(new ImageItem(source, alt, width, height, Link));

    public void Push(SpanStyle style) => _open[style] = _open.GetValueOrDefault(style) + 1;

    public void Pop(SpanStyle style)
    {
        if (_open.GetValueOrDefault(style) > 0)
        {
            _open[style]--;
        }
    }

    public void PushLink(string? url) => _links.Add(url ?? "");

    public void PopLink()
    {
        if (_links.Count > 0)
        {
            _links.RemoveAt(_links.Count - 1);
        }
    }

    /// <summary>Applies an inline HTML tag. Returns false for tags it does not know (they are ignored).</summary>
    public bool Tag(HtmlToken token)
    {
        if (token.Kind == HtmlTokenKind.Text)
        {
            Text(HtmlLite.CollapseWhitespace(token.Text));
            return true;
        }

        var start = token.Kind == HtmlTokenKind.Start;
        switch (token.Name)
        {
            case "br":
                if (start)
                {
                    Break();
                }

                return true;
            case "img":
                if (start && token.Attribute("src") is { Length: > 0 } src)
                {
                    Image(src, token.Attribute("alt") ?? "", Size(token.Attribute("width")), Size(token.Attribute("height")));
                }

                return true;
            case "a":
                if (start)
                {
                    PushLink(token.Attribute("href"));
                }
                else
                {
                    PopLink();
                }

                return true;
        }

        if (TagStyles.TryGetValue(token.Name, out var style))
        {
            if (token.SelfClosing)
            {
                return true;
            }

            if (start)
            {
                Push(style);
            }
            else
            {
                Pop(style);
            }

            return true;
        }

        return false;
    }

    /// <summary>The collected pieces with whitespace trimmed at the ends; the builder starts over.</summary>
    public List<InlineItem> Take()
    {
        var items = _items.ToList();
        _items.Clear();
        TrimStart(items);
        TrimEnd(items);
        return items;
    }

    private static void TrimStart(List<InlineItem> items)
    {
        while (items.Count > 0)
        {
            if (items[0] is BreakItem)
            {
                items.RemoveAt(0);
            }
            else if (items[0] is TextItem text)
            {
                var trimmed = text.Text.TrimStart();
                if (trimmed.Length == 0)
                {
                    items.RemoveAt(0);
                    continue;
                }

                items[0] = text with { Text = trimmed };
                return;
            }
            else
            {
                return;
            }
        }
    }

    private static void TrimEnd(List<InlineItem> items)
    {
        while (items.Count > 0)
        {
            if (items[^1] is BreakItem)
            {
                items.RemoveAt(items.Count - 1);
            }
            else if (items[^1] is TextItem text)
            {
                var trimmed = text.Text.TrimEnd();
                if (trimmed.Length == 0)
                {
                    items.RemoveAt(items.Count - 1);
                    continue;
                }

                items[^1] = text with { Text = trimmed };
                return;
            }
            else
            {
                return;
            }
        }
    }

    /// <summary>"120" or "120px" → 120; percentages and other units are ignored.</summary>
    public static double? Size(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^2];
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) && size > 0 ? size : null;
    }
}
