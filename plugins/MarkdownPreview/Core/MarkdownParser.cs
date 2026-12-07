using System;
using System.Collections.Generic;
using System.Linq;
using Markdig;
using Markdig.Extensions.Alerts;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Extensions.Yaml;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdHeading = Markdig.Syntax.HeadingBlock;
using MdParagraph = Markdig.Syntax.ParagraphBlock;

namespace MarkdownPreview.Core;

/// <summary>
/// Markdown (GitHub flavor: tables, task lists, strikethrough, alerts, autolinks, heading anchors)
/// to <see cref="PreviewBlock"/>s. Thread-safe: runs on a background thread while the user types.
/// </summary>
public static class MarkdownParser
{
    /// <summary>The same extensions for the preview and the HTML export.</summary>
    public static MarkdownPipeline Pipeline { get; } = new MarkdownPipelineBuilder()
        .UseAlertBlocks()
        .UsePipeTables()
        .UseGridTables()
        .UseTaskLists()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .UseAutoLinks()
        .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
        .UseYamlFrontMatter()
        .Build();

    public static List<PreviewBlock> Parse(string text)
    {
        var document = Markdown.Parse(text, Pipeline);
        var converter = new Converter(text);
        var blocks = converter.Blocks(document);
        foreach (var block in blocks)
        {
            block.Source = converter.SourceOf(block);
        }

        return blocks;
    }

    private sealed class Converter
    {
        private static readonly HashSet<string> BlockTags = new(StringComparer.Ordinal)
        {
            "p", "div", "center", "section", "article", "header", "footer", "main", "nav", "aside", "figure",
            "figcaption", "table", "thead", "tbody", "tfoot", "tr", "ul", "ol", "li", "blockquote", "pre",
            "h1", "h2", "h3", "h4", "h5", "h6", "dl", "dt", "dd", "hr", "picture",
        };

        private readonly string _text;
        private readonly int[] _lineStarts;

        public Converter(string text)
        {
            _text = text;
            _lineStarts = LineMap.LineStarts(text);
        }

        public string SourceOf(PreviewBlock block)
        {
            var start = _lineStarts[Math.Clamp(block.Line, 0, _lineStarts.Length - 1)];
            var endLine = block.EndLine + 1;
            var end = endLine < _lineStarts.Length ? _lineStarts[endLine] : _text.Length;
            return _text[start..Math.Max(start, end)];
        }

        private int EndLineOf(Block block) =>
            block.Span.End >= block.Span.Start && block.Span.End >= 0
                ? Math.Max(block.Line, LineMap.LineOf(_lineStarts, Math.Min(block.Span.End, Math.Max(0, _text.Length - 1))))
                : block.Line;

        /// <summary>Blocks of a container; HTML &lt;details&gt; groups the blocks up to its &lt;/details&gt;.</summary>
        public List<PreviewBlock> Blocks(ContainerBlock container)
        {
            var result = new List<PreviewBlock>();
            var open = new Stack<DetailsBlock>();

            foreach (var child in container)
            {
                if (child is HtmlBlock html)
                {
                    Html(html, result, open);
                    continue;
                }

                if (Convert(child) is { } block)
                {
                    Emit(result, open, block);
                }
            }

            // A <details> without </details> runs to the end.
            while (open.Count > 0)
            {
                var details = open.Pop();
                details.EndLine = Math.Max(details.EndLine, details.Children.Count > 0 ? details.Children[^1].EndLine : details.Line);
            }

            return result;
        }

        private static void Emit(List<PreviewBlock> result, Stack<DetailsBlock> open, PreviewBlock block)
        {
            if (open.Count > 0)
            {
                var details = open.Peek();
                details.Children.Add(block);
                details.EndLine = Math.Max(details.EndLine, block.EndLine);
            }
            else
            {
                result.Add(block);
            }
        }

        private PreviewBlock? Convert(Block block)
        {
            var line = block.Line;
            var endLine = EndLineOf(block);
            switch (block)
            {
                case MdHeading heading:
                    return new HeadingBlock
                    {
                        Line = line, EndLine = endLine, Level = heading.Level, Inlines = Inlines(heading.Inline),
                        Id = heading.TryGetAttributes()?.Id,
                    };
                case MdParagraph paragraph:
                    var inlines = Inlines(paragraph.Inline);
                    return inlines.Count == 0 ? null : new ParagraphBlock { Line = line, EndLine = endLine, Inlines = inlines };
                case YamlFrontMatterBlock yaml:
                    return new CodeBlockItem { Line = line, EndLine = endLine, Language = "yaml", Text = yaml.Lines.ToString() };
                case FencedCodeBlock fenced:
                    return new CodeBlockItem
                    {
                        Line = line, EndLine = endLine, Language = fenced.Info?.Trim() ?? "", Text = fenced.Lines.ToString(),
                    };
                case CodeBlock code:
                    return new CodeBlockItem { Line = line, EndLine = endLine, Language = "", Text = code.Lines.ToString() };
                case ThematicBreakBlock:
                    return new RuleBlock { Line = line, EndLine = endLine };
                case AlertBlock alert:
                    return new QuoteBlockItem
                    {
                        Line = line, EndLine = endLine, Children = Blocks(alert), Alert = alert.Kind.ToString().ToUpperInvariant(),
                    };
                case QuoteBlock quote:
                    return new QuoteBlockItem { Line = line, EndLine = endLine, Children = Blocks(quote) };
                case ListBlock list:
                    return List(list, line, endLine);
                case Table table:
                    return Table(table, line, endLine);
                case LinkReferenceDefinitionGroup:
                case LinkReferenceDefinition:
                case BlankLineBlock:
                    return null;
                case LeafBlock leaf when leaf.Lines.Count > 0:
                    // Something this preview does not know: show its text.
                    var builder = new InlineBuilder();
                    builder.Text(leaf.Lines.ToString());
                    var items = builder.Take();
                    return items.Count == 0 ? null : new ParagraphBlock { Line = line, EndLine = endLine, Inlines = items };
                default:
                    return null;
            }
        }

        private ListBlockItem List(ListBlock list, int line, int endLine)
        {
            var items = new List<ListEntry>();
            foreach (var child in list)
            {
                if (child is not ListItemBlock item)
                {
                    continue;
                }

                bool? task = null;
                if (item.Count > 0 && item[0] is MdParagraph { Inline.FirstChild: TaskList taskList })
                {
                    task = taskList.Checked;
                }

                items.Add(new ListEntry { Children = Blocks(item), Task = task, Line = item.Line });
            }

            var start = 1;
            if (list.IsOrdered && int.TryParse(list.OrderedStart, out var parsed))
            {
                start = parsed;
            }

            return new ListBlockItem
            {
                Line = line, EndLine = endLine, Ordered = list.IsOrdered, Start = start, Loose = list.IsLoose, Items = items,
            };
        }

        private TableBlockItem Table(Table table, int line, int endLine)
        {
            var columns = table.ColumnDefinitions
                .Select(c => c.Alignment switch
                {
                    TableColumnAlign.Center => TextAlign.Center,
                    TableColumnAlign.Right => TextAlign.Right,
                    _ => TextAlign.Left,
                })
                .ToList();

            var rows = new List<TableRowItem>();
            foreach (var child in table)
            {
                if (child is not TableRow row)
                {
                    continue;
                }

                var cells = new List<IReadOnlyList<InlineItem>>();
                foreach (var cellBlock in row)
                {
                    if (cellBlock is not TableCell cell)
                    {
                        continue;
                    }

                    var builder = new InlineBuilder();
                    var first = true;
                    foreach (var part in cell)
                    {
                        if (part is LeafBlock { Inline: { } inline })
                        {
                            if (!first)
                            {
                                builder.Break();
                            }

                            AddInlines(inline, builder);
                            first = false;
                        }
                    }

                    cells.Add(builder.Take());
                }

                rows.Add(new TableRowItem { IsHeader = row.IsHeader, Cells = cells });
            }

            var width = Math.Max(columns.Count, rows.Count == 0 ? 0 : rows.Max(r => r.Cells.Count));
            while (columns.Count < width)
            {
                columns.Add(TextAlign.Left);
            }

            return new TableBlockItem { Line = line, EndLine = endLine, Columns = columns, Rows = rows };
        }

        // ---------- Inlines ----------

        private static List<InlineItem> Inlines(ContainerInline? container)
        {
            var builder = new InlineBuilder();
            if (container is not null)
            {
                AddInlines(container, builder);
            }

            return builder.Take();
        }

        private static void AddInlines(ContainerInline container, InlineBuilder builder)
        {
            foreach (var inline in container)
            {
                switch (inline)
                {
                    case LiteralInline literal:
                        builder.Text(literal.Content.ToString());
                        break;
                    case CodeInline code:
                        builder.Text(code.Content, SpanStyle.Code);
                        break;
                    case EmphasisInline emphasis:
                        var style = emphasis.DelimiterChar == '~'
                            ? SpanStyle.Strike
                            : emphasis.DelimiterCount >= 2 ? SpanStyle.Bold : SpanStyle.Italic;
                        builder.Push(style);
                        AddInlines(emphasis, builder);
                        builder.Pop(style);
                        break;
                    case LinkInline { IsImage: true } image:
                        builder.Image(image.Url ?? "", PlainText(image));
                        break;
                    case LinkInline link:
                        builder.PushLink(link.Url);
                        AddInlines(link, builder);
                        builder.PopLink();
                        break;
                    case AutolinkInline autolink:
                        builder.PushLink(autolink.IsEmail ? "mailto:" + autolink.Url : autolink.Url);
                        builder.Text(autolink.Url);
                        builder.PopLink();
                        break;
                    case LineBreakInline lineBreak:
                        if (lineBreak.IsHard)
                        {
                            builder.Break();
                        }
                        else
                        {
                            builder.Text(" ");
                        }

                        break;
                    case HtmlInline html:
                        foreach (var token in HtmlLite.Tokenize(html.Tag))
                        {
                            builder.Tag(token);
                        }

                        break;
                    case HtmlEntityInline entity:
                        builder.Text(entity.Transcoded.ToString());
                        break;
                    case TaskList:
                        break; // shown as the list item's check box
                    case ContainerInline other:
                        AddInlines(other, builder);
                        break;
                }
            }
        }

        private static string PlainText(ContainerInline container)
        {
            var builder = new InlineBuilder();
            AddInlines(container, builder);
            return string.Concat(builder.Take().OfType<TextItem>().Select(t => t.Text));
        }

        // ---------- HTML blocks ----------

        /// <summary>
        /// An HTML block: paragraphs and headings from its text and inline tags (alignment from
        /// align="center" or &lt;center&gt;), &lt;details&gt; / &lt;summary&gt; as a section that opens on click.
        /// Comments and unknown tags show nothing; the text inside unknown tags is shown.
        /// </summary>
        private void Html(HtmlBlock html, List<PreviewBlock> result, Stack<DetailsBlock> open)
        {
            var line = html.Line;
            var endLine = EndLineOf(html);
            var current = new InlineBuilder();
            InlineBuilder? summary = null;
            var aligns = new Stack<TextAlign>();
            int? headingLevel = null;

            foreach (var token in HtmlLite.Tokenize(html.Lines.ToString()))
            {
                var target = summary ?? current;
                switch (token.Kind)
                {
                    case HtmlTokenKind.Comment:
                        break;
                    case HtmlTokenKind.Text:
                        target.Tag(token);
                        break;
                    case HtmlTokenKind.Start when token.Name == "details":
                        Flush();
                        var details = new DetailsBlock { Line = line, EndLine = endLine, IsOpen = token.Attributes.ContainsKey("open") };
                        Emit(result, open, details);
                        open.Push(details);
                        break;
                    case HtmlTokenKind.End when token.Name == "details":
                        Flush();
                        if (open.Count > 0)
                        {
                            open.Pop().EndLine = endLine;
                        }

                        break;
                    case HtmlTokenKind.Start when token.Name == "summary":
                        Flush();
                        summary = new InlineBuilder();
                        break;
                    case HtmlTokenKind.End when token.Name == "summary":
                        if (summary is not null)
                        {
                            var items = summary.Take();
                            if (open.Count > 0)
                            {
                                open.Peek().Summary.AddRange(items);
                            }

                            summary = null;
                        }

                        break;
                    case HtmlTokenKind.Start when BlockTags.Contains(token.Name):
                        Flush();
                        if (token.Name == "hr")
                        {
                            Emit(result, open, new RuleBlock { Line = line, EndLine = endLine });
                            break;
                        }

                        if (!token.SelfClosing)
                        {
                            aligns.Push(AlignOf(token, aligns.Count > 0 ? aligns.Peek() : TextAlign.Left));
                        }

                        if (token.Name.Length == 2 && token.Name[0] == 'h' && char.IsAsciiDigit(token.Name[1]))
                        {
                            headingLevel = token.Name[1] - '0';
                        }
                        else if (token.Name == "li")
                        {
                            current.Text("• ");
                        }

                        break;
                    case HtmlTokenKind.End when BlockTags.Contains(token.Name):
                        Flush();
                        if (aligns.Count > 0)
                        {
                            aligns.Pop();
                        }

                        headingLevel = null;
                        break;
                    case HtmlTokenKind.End when token.Name is "td" or "th":
                        target.Text(" ");
                        break;
                    default:
                        target.Tag(token);
                        break;
                }
            }

            Flush();

            void Flush()
            {
                var items = current.Take();
                if (items.Count == 0)
                {
                    return;
                }

                var align = aligns.Count > 0 ? aligns.Peek() : TextAlign.Left;
                PreviewBlock block = headingLevel is { } level
                    ? new HeadingBlock { Line = line, EndLine = endLine, Level = level, Inlines = items, Align = align }
                    : new ParagraphBlock { Line = line, EndLine = endLine, Inlines = items, Align = align };
                Emit(result, open, block);
            }
        }

        private static TextAlign AlignOf(HtmlToken token, TextAlign inherited)
        {
            if (token.Name == "center")
            {
                return TextAlign.Center;
            }

            return token.Attribute("align")?.Trim().ToLowerInvariant() switch
            {
                "center" or "middle" => TextAlign.Center,
                "right" => TextAlign.Right,
                "left" => TextAlign.Left,
                _ => inherited,
            };
        }
    }
}
