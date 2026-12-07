using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Sdk;
using MarkdownPreview.Core;
using Atoll.Core.Localization;
using TextAlign = MarkdownPreview.Core.TextAlign;

namespace MarkdownPreview.Views;

/// <summary>What the controls of the preview need from the outside.</summary>
internal sealed class RenderContext
{
    public required Func<string, string?, IReadOnlyList<IReadOnlyList<CodeRun>>?> Colorize { get; init; }

    /// <summary>A link was clicked: an address, a file or "#heading".</summary>
    public required Action<string> OpenLink { get; init; }

    /// <summary>A double click on a block: show its (zero-based, current) source line in the editor.</summary>
    public required Action<int> Reveal { get; init; }

    public required ImageCache Images { get; init; }

    /// <summary>Folder of the Markdown file: relative image paths start here.</summary>
    public required string? BaseFolder { get; init; }
}

/// <summary>
/// Turns a <see cref="PreviewBlock"/> into Avalonia controls in the current theme colors (theme
/// brushes are read when the renderer is created; a new renderer is made when the theme changes).
/// </summary>
internal sealed class BlockRenderer
{
    public const double FontSize = 14;
    public const double ContentWidth = 860;

    private static readonly FontFamily CodeFont = new("Cascadia Code,Consolas,Courier New");
    private static readonly double[] HeadingSizes = { 26, 21, 17.5, 15.5, 14, 13 };
    private static readonly string[] Bullets = { "•", "◦", "▪" };

    private static readonly Dictionary<string, (string Title, string Color)> Alerts = new()
    {
        ["NOTE"] = ("Note", "#4493F8"),
        ["TIP"] = ("Tip", "#3FB950"),
        ["IMPORTANT"] = ("Important", "#AB7DF8"),
        ["WARNING"] = ("Warning", "#D29922"),
        ["CAUTION"] = ("Caution", "#F85149"),
    };

    private readonly RenderContext _context;
    private readonly Dictionary<string, IBrush> _codeBrushes = new(StringComparer.OrdinalIgnoreCase);

    public BlockRenderer(RenderContext context)
    {
        _context = context;
        Text = Theme("Ide.Text", Brushes.White);
        Muted = Theme("Ide.TextMuted", Brushes.Gray);
        Accent = Theme("Ide.Accent", Brushes.CornflowerBlue);
        Border = Theme("Ide.Border", Brushes.DimGray);
        Surface = Theme("Ide.Surface2", Brushes.DimGray);
        Mark = Theme("Ide.MatchBg", Brushes.DarkGoldenrod);
    }

    public IBrush Text { get; }
    public IBrush Muted { get; }
    public IBrush Accent { get; }
    public IBrush Border { get; }
    public IBrush Surface { get; }
    public IBrush Mark { get; }

    /// <summary>A theme brush from the application resources (the IDE keeps its theme there).</summary>
    public static IBrush Theme(string key, IBrush fallback)
    {
        var app = Application.Current;
        return app is not null && app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is IBrush brush
            ? brush
            : fallback;
    }

    /// <summary>A top-level block with the space around it.</summary>
    public Control Build(PreviewBlock top)
    {
        var control = Block(top, top, 0);
        var spaceAbove = top is HeadingBlock { Level: <= 2 } ? 14 : top is HeadingBlock ? 8 : 0;
        control.Margin = new Thickness(0, spaceAbove, 0, 14);
        return control;
    }

    private Control Block(PreviewBlock block, PreviewBlock top, int listDepth)
    {
        Control control = block switch
        {
            HeadingBlock heading => Heading(heading),
            ParagraphBlock paragraph => Paragraph(paragraph.Inlines, FontSize, FontWeight.Normal, paragraph.Align),
            CodeBlockItem code => Code(code),
            QuoteBlockItem quote => Quote(quote, top, listDepth),
            ListBlockItem list => List(list, top, listDepth),
            TableBlockItem table => Table(table),
            DetailsBlock details => Details(details, top, listDepth),
            RuleBlock => new Border { Height = 2, Background = Border, Margin = new Thickness(0, 4), CornerRadius = new CornerRadius(1) },
            _ => new Panel(),
        };

        control.DoubleTapped += (_, e) =>
        {
            if (!e.Handled)
            {
                e.Handled = true;
                _context.Reveal(block.Line + top.Shift);
            }
        };
        return control;
    }

    // ---------- Text ----------

    private Control Heading(HeadingBlock heading)
    {
        var level = Math.Clamp(heading.Level, 1, 6);
        var text = Paragraph(heading.Inlines, HeadingSizes[level - 1], FontWeight.SemiBold, heading.Align);
        if (level == 6)
        {
            text.Foreground = Muted;
        }

        if (level > 2)
        {
            return text;
        }

        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(text);
        panel.Children.Add(new Border { Height = 1, Background = Border });
        return panel;
    }

    private SelectableTextBlock Paragraph(IReadOnlyList<InlineItem> items, double size, FontWeight weight, TextAlign align)
    {
        var block = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = size,
            FontWeight = weight,
            LineSpacing = LineSpacing(size),
            TextAlignment = Alignment(align),
            SelectionBrush = Mark,
        };
        var links = new Dictionary<IBrush, string>(ReferenceEqualityComparer.Instance);
        AddInlines(block.Inlines ??= new InlineCollection(), items, size, links);
        if (links.Count > 0)
        {
            AttachLinks(block, links);
        }

        return block;
    }

    /// <summary>
    /// Space between lines. Spacing, not a fixed line height: a fixed height would cut pictures
    /// and other tall pieces inside the line.
    /// </summary>
    private static double LineSpacing(double size) => Math.Round(size * 0.4);

    private static TextAlignment Alignment(TextAlign align) => align switch
    {
        TextAlign.Center => TextAlignment.Center,
        TextAlign.Right => TextAlignment.Right,
        _ => TextAlignment.Left,
    };

    /// <param name="links">
    /// Gets a brush per link: link text is an ordinary run (it wraps and selects like the text
    /// around it) painted with its own brush instance, which tells which link is under the mouse.
    /// </param>
    private void AddInlines(InlineCollection inlines, IReadOnlyList<InlineItem> items, double size, Dictionary<IBrush, string>? links)
    {
        foreach (var item in items)
        {
            switch (item)
            {
                case BreakItem:
                    inlines.Add(new LineBreak());
                    break;
                case ImageItem image:
                    inlines.Add(new InlineUIContainer(Image(image)) { BaselineAlignment = BaselineAlignment.Bottom });
                    break;
                case TextItem text:
                    var run = StyledRun(text.Text, text.Style, size);
                    if (text.Link is { Length: > 0 } link && links is not null)
                    {
                        var brush = new SolidColorBrush(Accent is ISolidColorBrush solid ? solid.Color : Colors.CornflowerBlue);
                        links[brush] = link;
                        run.Foreground = brush;
                    }

                    inlines.Add(run);
                    break;
            }
        }
    }

    private Run StyledRun(string text, SpanStyle style, double size)
    {
        if (style.HasFlag(SpanStyle.Sub) || style.HasFlag(SpanStyle.Sup))
        {
            // Unicode sub- and superscript letters sit right in the line; others get a smaller font.
            if (ScriptText.Convert(text, style.HasFlag(SpanStyle.Sup)) is { } scripted)
            {
                text = scripted;
                style &= ~(SpanStyle.Sub | SpanStyle.Sup);
            }
        }

        if (style.HasFlag(SpanStyle.Kbd))
        {
            text = "\u2009" + text + "\u2009"; // thin spaces inside the key's background
        }

        var run = new Run(text);
        if (style.HasFlag(SpanStyle.Bold))
        {
            run.FontWeight = FontWeight.SemiBold;
        }

        if (style.HasFlag(SpanStyle.Italic))
        {
            run.FontStyle = FontStyle.Italic;
        }

        if (style.HasFlag(SpanStyle.Strike))
        {
            run.TextDecorations = TextDecorations.Strikethrough;
        }

        if (style.HasFlag(SpanStyle.Code) || style.HasFlag(SpanStyle.Kbd))
        {
            run.FontFamily = CodeFont;
            run.FontSize = size * (style.HasFlag(SpanStyle.Kbd) ? 0.85 : 0.9);
            run.Background = Surface;
        }

        if (style.HasFlag(SpanStyle.Mark))
        {
            run.Background = Mark;
        }

        if (style.HasFlag(SpanStyle.Sub) || style.HasFlag(SpanStyle.Sup))
        {
            run.FontSize = size * 0.75;
        }

        return run;
    }

    /// <summary>Opens links on click (not after selecting text), shows the hand and the address over them.</summary>
    private void AttachLinks(SelectableTextBlock block, Dictionary<IBrush, string> links)
    {
        Point? pressed = null;
        block.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            pressed = e.GetCurrentPoint(block).Properties.IsLeftButtonPressed ? e.GetPosition(block) : null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        block.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            var position = e.GetPosition(block);
            if (pressed is { } start && e.InitialPressMouseButton == MouseButton.Left &&
                Math.Abs(position.X - start.X) < 4 && Math.Abs(position.Y - start.Y) < 4 &&
                LinkAt(block, links, position) is { } link)
            {
                e.Handled = true;
                block.ClearSelection();
                _context.OpenLink(link);
            }

            pressed = null;
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        string? shown = null;
        block.PointerMoved += (_, e) =>
        {
            var link = LinkAt(block, links, e.GetPosition(block));
            if (link == shown)
            {
                return;
            }

            shown = link;
            block.Cursor = link is null ? null : new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(block, link);
            ToolTip.SetIsOpen(block, link is not null);
        };
        block.PointerExited += (_, _) =>
        {
            shown = null;
            block.Cursor = null;
            ToolTip.SetIsOpen(block, false);
            ToolTip.SetTip(block, null);
        };
    }

    /// <summary>The link under a point of the text block: the brush of the text run there.</summary>
    private static string? LinkAt(TextBlock block, Dictionary<IBrush, string> links, Point point)
    {
        var layout = block.TextLayout;
        var local = new Point(point.X - block.Padding.Left, point.Y - block.Padding.Top);
        var hit = layout.HitTestPoint(local);
        if (!hit.IsInside)
        {
            return null;
        }

        foreach (var line in layout.TextLines)
        {
            var position = line.FirstTextSourceIndex;
            foreach (var run in line.TextRuns)
            {
                if (hit.TextPosition >= position && hit.TextPosition < position + run.Length)
                {
                    return run.Properties?.ForegroundBrush is { } brush && links.TryGetValue(brush, out var link) ? link : null;
                }

                position += run.Length;
            }
        }

        return null;
    }

    private void Clickable(Control control, string link)
    {
        control.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                _context.OpenLink(link);
            }
        };
    }

    // ---------- Images ----------

    private Control Image(ImageItem item)
    {
        var path = _context.Images.Resolve(item.Source, _context.BaseFolder);
        Control result;
        if (path is null)
        {
            // Not a local picture this preview can show (an address, SVG, a missing file): its text instead.
            var name = item.Alt.Length > 0 ? item.Alt : Path.GetFileName(item.Source.Split('?', '#')[0]);
            result = new Border
            {
                Background = Surface,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1),
                Margin = new Thickness(0, 1, 2, 1),
                Child = new TextBlock { Text = "▣ " + name, Foreground = Muted, FontSize = FontSize * 0.85 },
            };
            ToolTip.SetTip(result, item.Source);
            var target = item.Link ?? (ImageCache.IsRemote(item.Source) ? item.Source : null);
            if (target is not null)
            {
                result.Cursor = new Cursor(StandardCursorType.Hand);
                Clickable(result, target);
            }

            return result;
        }

        var image = new Avalonia.Controls.Image
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            MaxWidth = ContentWidth,
        };
        if (item.Width is { } width) image.Width = width;
        if (item.Height is { } height) image.Height = height;
        if (item.Alt.Length > 0) ToolTip.SetTip(image, item.Alt);
        _context.Images.Load(path, bitmap => image.Source = bitmap);

        if (item.Link is { } link)
        {
            image.Cursor = new Cursor(StandardCursorType.Hand);
            Clickable(image, link);
        }

        return image;
    }

    // ---------- Code ----------

    private Control Code(CodeBlockItem code)
    {
        var source = code.Text.TrimEnd('\r', '\n');
        var text = new SelectableTextBlock
        {
            FontFamily = CodeFont,
            FontSize = 13,
            LineHeight = 19,
            TextWrapping = TextWrapping.NoWrap,
            SelectionBrush = Mark,
        };

        var lines = _context.Colorize(source, code.Language.Length > 0 ? code.Language : null);
        if (lines is null)
        {
            text.Text = source;
        }
        else
        {
            var inlines = text.Inlines ??= new InlineCollection();
            for (var i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                {
                    inlines.Add(new LineBreak());
                }

                foreach (var part in lines[i])
                {
                    var run = new Run(part.Text);
                    if (part.Color is { } color && CodeBrush(color) is { } brush) run.Foreground = brush;
                    if (part.Bold) run.FontWeight = FontWeight.Bold;
                    if (part.Italic) run.FontStyle = FontStyle.Italic;
                    inlines.Add(run);
                }
            }
        }

        var copy = new Button
        {
            Content = L.T("markdown.copy", "Copy"),
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -4, -8, 0),
            IsVisible = false,
        };
        copy.Classes.Add("flat");
        copy.Classes.Add("small");
        copy.Click += (_, _) =>
        {
            if (TopLevel.GetTopLevel(copy)?.Clipboard is { } clipboard)
            {
                _ = clipboard.SetTextAsync(source);
                copy.Content = L.T("markdown.copied", "Copied");
            }
        };

        var grid = new Grid();
        grid.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = text,
        });
        grid.Children.Add(copy);

        var border = new Border
        {
            Background = Surface,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10),
            Child = grid,
        };
        border.PointerEntered += (_, _) => copy.IsVisible = true;
        border.PointerExited += (_, _) =>
        {
            copy.IsVisible = false;
            copy.Content = L.T("markdown.copy", "Copy");
        };
        return border;
    }

    private IBrush? CodeBrush(string color)
    {
        if (_codeBrushes.TryGetValue(color, out var brush))
        {
            return brush;
        }

        if (!Color.TryParse(color, out var parsed))
        {
            return null;
        }

        brush = new SolidColorBrush(parsed);
        _codeBrushes[color] = brush;
        return brush;
    }

    // ---------- Containers ----------

    private StackPanel Children(IReadOnlyList<PreviewBlock> blocks, PreviewBlock top, int listDepth, double spacing = 12)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var child in blocks)
        {
            panel.Children.Add(Block(child, top, listDepth));
        }

        return panel;
    }

    private Control Quote(QuoteBlockItem quote, PreviewBlock top, int listDepth)
    {
        var content = Children(quote.Children, top, listDepth, 8);
        IBrush edge = Border;
        if (quote.Alert is { } kind && Alerts.TryGetValue(kind, out var alert) && Color.TryParse(alert.Color, out var color))
        {
            edge = new SolidColorBrush(color);
            content.Children.Insert(0, new TextBlock { Text = alert.Title, FontWeight = FontWeight.SemiBold, Foreground = edge });
        }
        else
        {
            TextElement.SetForeground(content, Muted);
        }

        return new Border
        {
            BorderBrush = edge,
            BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(14, 2, 0, 2),
            Child = content,
        };
    }

    private Control List(ListBlockItem list, PreviewBlock top, int listDepth)
    {
        var spacing = list.Loose ? 8 : 3;
        var panel = new StackPanel { Spacing = spacing };
        var number = list.Start;
        foreach (var item in list.Items)
        {
            var marker = new TextBlock
            {
                FontSize = FontSize,
                LineSpacing = LineSpacing(FontSize),
                TextAlignment = TextAlignment.Right,
                MinWidth = list.Ordered ? 22 : 14,
                Margin = new Thickness(0, 0, 8, 0),
            };

            if (item.Task is { } done)
            {
                marker.Text = done ? "☑" : "☐";
                marker.Foreground = done ? Accent : Muted;
            }
            else if (list.Ordered)
            {
                marker.Text = $"{number}.";
            }
            else
            {
                marker.Text = Bullets[listDepth % Bullets.Length];
                marker.Foreground = Muted;
            }

            number++;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            row.Children.Add(marker);
            var content = Children(item.Children, top, listDepth + 1, spacing);
            Grid.SetColumn(content, 1);
            row.Children.Add(content);
            panel.Children.Add(row);
        }

        return panel;
    }

    private Control Table(TableBlockItem table)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var _ in table.Columns)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        }

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < table.Columns.Count; c++)
            {
                var items = c < row.Cells.Count ? row.Cells[c] : Array.Empty<InlineItem>();
                var text = Paragraph(items, FontSize, row.IsHeader ? FontWeight.SemiBold : FontWeight.Normal, table.Columns[c]);
                text.MaxWidth = 420;
                var cell = new Border
                {
                    BorderBrush = Border,
                    BorderThickness = new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1),
                    Padding = new Thickness(10, 5),
                    Background = row.IsHeader ? Surface : null,
                    Child = text,
                };
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        return new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = grid,
        };
    }

    private Control Details(DetailsBlock details, PreviewBlock top, int listDepth)
    {
        var arrow = new TextBlock { Text = details.IsOpen ? "▾" : "▸", Foreground = Muted, Width = 16, FontSize = FontSize };
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = FontSize, FontWeight = FontWeight.SemiBold };
        var items = details.Summary.Count > 0 ? details.Summary : new List<InlineItem> { new TextItem(L.T("markdown.details", "Details")) };
        AddInlines(summary.Inlines ??= new InlineCollection(), items, FontSize, null);

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        header.Children.Add(arrow);
        Grid.SetColumn(summary, 1);
        header.Children.Add(summary);

        var content = Children(details.Children, top, listDepth);
        content.Margin = new Thickness(16, 10, 0, 0);
        content.IsVisible = details.IsOpen;

        header.PointerPressed += (_, e) =>
        {
            if (e.Handled || !e.GetCurrentPoint(header).Properties.IsLeftButtonPressed)
            {
                return;
            }

            e.Handled = true;
            details.IsOpen = !details.IsOpen;
            content.IsVisible = details.IsOpen;
            arrow.Text = details.IsOpen ? "▾" : "▸";
        };

        var panel = new StackPanel();
        panel.Children.Add(header);
        panel.Children.Add(content);
        return panel;
    }
}
