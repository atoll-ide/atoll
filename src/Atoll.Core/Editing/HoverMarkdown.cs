using System;
using System.Collections.Generic;
using System.Net;
using System.Text;

namespace Atoll.Core.Editing;

/// <summary>
/// A piece of a paragraph with one style; <see cref="Link"/> is an http(s) address to open, or — when the
/// text was parsed with local links allowed — an absolute file path (maybe with "#L12" or ":12").
/// </summary>
[PluginApi]
public sealed record MarkdownRun(string Text, bool Code = false, bool Bold = false, bool Italic = false, string? Link = null);

[PluginApi]
public abstract record MarkdownBlock;

/// <summary>A fenced code block (```lang ... ```).</summary>
[PluginApi]
public sealed record MarkdownCode(string Language, string Text) : MarkdownBlock;

/// <summary>
/// Text with inline styles; <see cref="Bullet"/> for list items ("-", "*", "+"), <see cref="Marker"/> for
/// numbered ones ("1."), <see cref="Indent"/> how deep a nested item is (0 at the top).
/// </summary>
[PluginApi]
public sealed record MarkdownParagraph(IReadOnlyList<MarkdownRun> Runs, bool Bullet = false, bool Heading = false,
    string? Marker = null, int Indent = 0) : MarkdownBlock;

/// <summary>A horizontal rule (---): language servers put it between parts of a hover.</summary>
public sealed record MarkdownRule : MarkdownBlock;

/// <summary>
/// The small part of markdown that hovers and parameter hints of language servers use: fenced code,
/// paragraphs, list items, headings, rules, and inline `code`, **bold**, *italic*, [links](url),
/// &lt;https://autolinks&gt; and backslash escapes. Images are left out (servers put badges there).
/// Anything else is shown as text. Raw HTML is not rendered; common entities are decoded.
/// </summary>
[PluginApi]
public static class HoverMarkdown
{
    /// <param name="localLinks">Keep links to absolute file paths (an agent's answer about the project); hovers do not.</param>
    public static IReadOnlyList<MarkdownBlock> Parse(string markdown, bool localLinks = false)
    {
        var blocks = new List<MarkdownBlock>();
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var paragraph = new List<string>();
        var bullet = false;
        string? marker = null;
        var indent = 0;

        void Flush()
        {
            if (paragraph.Count > 0)
            {
                blocks.Add(new MarkdownParagraph(ParseInline(string.Join(" ", paragraph), localLinks), bullet, Marker: marker, Indent: indent));
                paragraph.Clear();
            }

            bullet = false;
            marker = null;
            indent = 0;
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                Flush();
                var fence = trimmed[..3];
                var language = trimmed[3..].Trim();
                var code = new StringBuilder();
                for (i++; i < lines.Length && !lines[i].Trim().StartsWith(fence, StringComparison.Ordinal); i++)
                {
                    code.Append(code.Length > 0 ? "\n" : "").Append(lines[i]);
                }

                blocks.Add(new MarkdownCode(language, code.ToString().TrimEnd()));
                continue;
            }

            if (trimmed.Length == 0)
            {
                Flush();
                continue;
            }

            if (IsRule(trimmed))
            {
                Flush();
                blocks.Add(new MarkdownRule());
                continue;
            }

            if (trimmed.StartsWith('#'))
            {
                Flush();
                blocks.Add(new MarkdownParagraph(ParseInline(trimmed.TrimStart('#').Trim(), localLinks), Heading: true));
                continue;
            }

            if (trimmed.Length > 2 && trimmed[0] is '-' or '*' or '+' && trimmed[1] == ' ')
            {
                Flush();
                paragraph.Add(trimmed[2..]);
                bullet = true;
                indent = IndentOf(line);
                continue;
            }

            // "1. text" or "1) text": a numbered item keeps its own number.
            var digits = 0;
            while (digits < trimmed.Length && digits < 4 && char.IsAsciiDigit(trimmed[digits]))
            {
                digits++;
            }

            if (digits > 0 && digits + 1 < trimmed.Length && trimmed[digits] is '.' or ')' && trimmed[digits + 1] == ' ')
            {
                Flush();
                paragraph.Add(trimmed[(digits + 2)..]);
                marker = trimmed[..(digits + 1)];
                indent = IndentOf(line);
                continue;
            }

            // A continuation line indented under a list item stays in the item.
            if (paragraph.Count > 0 && (bullet || marker is not null) && char.IsWhiteSpace(line[0]))
            {
                paragraph.Add(trimmed);
                continue;
            }

            // A line ending with two spaces or a backslash is a hard break: keep it as its own paragraph.
            paragraph.Add(trimmed.TrimEnd('\\'));
            if (line.EndsWith("  ", StringComparison.Ordinal) || line.EndsWith('\\'))
            {
                Flush();
            }
        }

        Flush();

        // Rules at the very start or end, or two in a row, show nothing useful.
        for (var i = blocks.Count - 1; i >= 0; i--)
        {
            if (blocks[i] is MarkdownRule && (i == 0 || i == blocks.Count - 1 || blocks[i - 1] is MarkdownRule))
            {
                blocks.RemoveAt(i);
            }
        }

        return blocks;
    }

    /// <summary>How deep a list item is nested: every two leading spaces (or a tab) are one level, at most 4.</summary>
    private static int IndentOf(string line)
    {
        var width = 0;
        foreach (var c in line)
        {
            if (c == ' ')
            {
                width++;
            }
            else if (c == '\t')
            {
                width += 2;
            }
            else
            {
                break;
            }
        }

        return Math.Min(width / 2, 4);
    }

    private static bool IsRule(string line)
    {
        var compact = line.Replace(" ", "", StringComparison.Ordinal);
        return compact.Length >= 3 && (compact.Trim('-').Length == 0 || compact.Trim('*').Length == 0 || compact.Trim('_').Length == 0);
    }

    /// <summary>Inline styles of one paragraph.</summary>
    /// <param name="localLinks">Keep links to absolute file paths (see <see cref="MarkdownRun.Link"/>).</param>
    public static IReadOnlyList<MarkdownRun> ParseInline(string text, bool localLinks = false)
    {
        var runs = new List<MarkdownRun>();
        var current = new StringBuilder();
        var bold = false;
        var italic = false;

        void Emit()
        {
            if (current.Length > 0)
            {
                runs.Add(new MarkdownRun(Decode(current.ToString()), Bold: bold, Italic: italic));
                current.Clear();
            }
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (c == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1]))
            {
                current.Append(text[++i]);
                continue;
            }

            if (c == '`')
            {
                var ticks = 1;
                while (i + ticks < text.Length && text[i + ticks] == '`')
                {
                    ticks++;
                }

                var marker = new string('`', ticks);
                var end = text.IndexOf(marker, i + ticks, StringComparison.Ordinal);
                if (end > 0)
                {
                    Emit();
                    runs.Add(new MarkdownRun(text[(i + ticks)..end].Trim(), Code: true, Bold: bold, Italic: italic));
                    i = end + ticks - 1;
                    continue;
                }
            }

            if ((c == '*' || c == '_') && i + 1 < text.Length && text[i + 1] == c)
            {
                Emit();
                bold = !bold;
                i++;
                continue;
            }

            // *italic*; "_" opens only at the start of a word and closes only at its end, so snake_case stays as it is.
            if (c == '*' || (c == '_' && (italic ? EndsWord(text, i) : StartsWord(text, i))))
            {
                if (italic || text.IndexOf(c, i + 1) > i + 1)
                {
                    Emit();
                    italic = !italic;
                    continue;
                }
            }

            // ![alt](url): an image (a badge, an icon) — left out.
            if (c == '!' && i + 1 < text.Length && text[i + 1] == '[' && LinkAt(text, i + 1) is { } image)
            {
                i = image.End;
                continue;
            }

            if (c == '[' && LinkAt(text, i) is { } link)
            {
                Emit();
                runs.Add(new MarkdownRun(Decode(link.Text), Bold: bold, Italic: italic, Link: WebLink(link.Url) ?? (localLinks ? LocalLink(link.Url) : null)));
                i = link.End;
                continue;
            }

            // A bare https://... address (plain-text documentation): a link up to the next space.
            if ((c == 'h') && (i == 0 || char.IsWhiteSpace(text[i - 1]) || text[i - 1] == '(')
                && (text.AsSpan(i).StartsWith("https://") || text.AsSpan(i).StartsWith("http://")))
            {
                var stop = i;
                while (stop < text.Length && !char.IsWhiteSpace(text[stop]) && text[stop] is not (')' or '>'))
                {
                    stop++;
                }

                var address = text[i..stop].TrimEnd('.', ',', ';');
                Emit();
                runs.Add(new MarkdownRun(address, Bold: bold, Italic: italic, Link: address));
                i += address.Length - 1;
                continue;
            }

            // <https://example.com>
            if (c == '<' && text.IndexOf('>', i + 1) is var gt and > 0 && WebLink(text[(i + 1)..gt]) is { } url && !url.Contains(' '))
            {
                Emit();
                runs.Add(new MarkdownRun(url, Bold: bold, Italic: italic, Link: url));
                i = gt;
                continue;
            }

            current.Append(c);
        }

        Emit();
        return runs;
    }

    /// <summary>[text](url) starting at <paramref name="start"/> (the "["): its parts and the index of the closing ")".</summary>
    private static (string Text, string Url, int End)? LinkAt(string text, int start)
    {
        var close = text.IndexOf("](", start + 1, StringComparison.Ordinal);
        var paren = close > 0 ? text.IndexOf(')', close + 2) : -1;
        if (paren < 0)
        {
            return null;
        }

        var url = text[(close + 2)..paren].Trim();
        var space = url.IndexOf(' '); // [text](url "title")
        return (text[(start + 1)..close], space > 0 ? url[..space] : url, paren);
    }

    /// <summary>The address when it is http(s), else null (no file:, command: or javascript: links).</summary>
    private static string? WebLink(string url) =>
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            ? url
            : null;

    /// <summary>
    /// An absolute file path a link points to ("D:/p/a.cs", "D:\p\a.cs#L12", "file:///D:/p/a.cs"), or null:
    /// relative paths, other schemes and anything that is not a path are not links.
    /// </summary>
    public static string? LocalLink(string url)
    {
        var path = url;
        if (path.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
        {
            path = Uri.UnescapeDataString(path["file:///".Length..]);
        }

        var isWindowsPath = path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '/' or '\\';
        var isRootedUnix = path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal);
        return (isWindowsPath || isRootedUnix) && path.IndexOfAny(['<', '>', '"', '|', '?', '*']) < 0 ? path : null;
    }

    /// <summary>"_" at <paramref name="i"/> has no word character before it and something after it: "_@param_".</summary>
    private static bool StartsWord(string text, int i) =>
        (i == 0 || !char.IsLetterOrDigit(text[i - 1])) && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]);

    /// <summary>"_" at <paramref name="i"/> has no word character after it: the end of "_@param_".</summary>
    private static bool EndsWord(string text, int i) => i + 1 >= text.Length || !char.IsLetterOrDigit(text[i + 1]);

    private static bool IsEscapable(char c) => "\\`*_{}[]()#+-.!|<>~".Contains(c);

    private static string Decode(string text) => text.Contains('&') ? WebUtility.HtmlDecode(text) : text;
}
