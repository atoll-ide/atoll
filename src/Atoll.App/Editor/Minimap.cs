using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;

namespace Atoll.App.Editor;

/// <summary>
/// A small picture of the file to the right of the code: each line is 2 px high, each character 1 px wide, drawn
/// as blocks of the text color; the part on screen is a translucent box. A click or a drag scrolls the code.
/// Only the lines the minimap shows are drawn (a few hundred, one geometry), so a file of a million lines costs
/// the same as a short one. When the file is taller than the minimap, the minimap scrolls with the code.
/// </summary>
public sealed class Minimap : Control
{
    private const double LineHeight = 2;
    private const double CharWidth = 1;
    private const int MaxColumns = 160;

    private TextEditor? _editor;
    private TextDocument? _document;
    private ScrollViewer? _scroll;
    private bool _dragging;
    private readonly List<(int Start, Color? Color)> _lineColors = new();

    /// <summary>The token colors of a line (index from 0); false: draw it in the text color. Set by the editor's highlighter.</summary>
    public Func<int, List<(int Start, Color? Color)>, bool>? LineColors { get; set; }

    public Minimap()
    {
        Width = 80;
        Cursor = new Cursor(StandardCursorType.Arrow);
        ClipToBounds = true;
    }

    public void Attach(TextEditor editor)
    {
        _editor = editor;
        var textView = editor.TextArea.TextView;
        textView.ScrollOffsetChanged += (_, _) => InvalidateVisual();
        textView.VisualLinesChanged += (_, _) => InvalidateVisual();
        editor.DocumentChanged += (_, _) => Follow(editor.Document);
        Follow(editor.Document);
    }

    private void Follow(TextDocument? document)
    {
        if (_document is not null)
        {
            _document.TextChanged -= OnTextChanged;
        }

        _document = document;
        if (_document is not null)
        {
            _document.TextChanged += OnTextChanged;
        }

        InvalidateVisual();
    }

    private void OnTextChanged(object? sender, EventArgs e) => InvalidateVisual();

    /// <summary>How far the minimap itself is scrolled: in step with the code when the file is taller than it.</summary>
    private double MiniScroll(int lines)
    {
        if (_editor is null)
        {
            return 0;
        }

        var content = lines * LineHeight;
        var room = content - Bounds.Height;
        var range = _editor.ExtentHeight - _editor.ViewportHeight;
        return room > 0 && range > 0 ? Math.Clamp(_editor.VerticalOffset / range, 0, 1) * room : 0;
    }

    public override void Render(DrawingContext context)
    {
        // Transparent, but there: the whole strip takes clicks.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_editor is null || _document is not { } document || document.LineCount == 0)
        {
            return;
        }

        var lines = document.LineCount;
        var miniScroll = MiniScroll(lines);
        var first = Math.Max(1, (int)(miniScroll / LineHeight) + 1);
        var last = Math.Min(lines, first + (int)(Bounds.Height / LineHeight) + 1);
        var tabSize = _editor.Options.IndentationSize;
        var maxColumns = Math.Min(MaxColumns, (int)(Bounds.Width / CharWidth));

        // One figure per color: blocks of a token take its theme color (the text color without highlighting).
        var ink = Brush("Ide.Text", Colors.Gray);
        var figures = new Dictionary<Color, (StreamGeometry Geometry, StreamGeometryContext Context)>();
        StreamGeometryContext FigureFor(Color color)
        {
            if (!figures.TryGetValue(color, out var entry))
            {
                var geometry = new StreamGeometry();
                entry = (geometry, geometry.Open());
                figures[color] = entry;
            }

            return entry.Context;
        }

        for (var number = first; number <= last; number++)
        {
            var line = document.GetLineByNumber(number);
            var y = (number - 1) * LineHeight - miniScroll;
            var text = document.GetText(line.Offset, Math.Min(line.Length, maxColumns * 2));
            var colored = LineColors?.Invoke(number - 1, _lineColors) == true;
            var token = 0;
            var column = 0;
            var runStart = -1;
            var runColor = ink;
            for (var i = 0; i < text.Length && column < maxColumns; i++)
            {
                var c = text[i];
                var color = ink;
                if (colored)
                {
                    while (token + 1 < _lineColors.Count && _lineColors[token + 1].Start <= i)
                    {
                        token++;
                    }

                    color = _lineColors[token].Color ?? ink;
                }

                var width = c == '\t' ? tabSize - column % tabSize : 1;
                if (char.IsWhiteSpace(c) || (runStart >= 0 && color != runColor))
                {
                    if (runStart >= 0)
                    {
                        Block(FigureFor(runColor), runStart, column, y);
                        runStart = -1;
                    }
                }

                if (!char.IsWhiteSpace(c) && runStart < 0)
                {
                    runStart = column;
                    runColor = color;
                }

                column += width;
            }

            if (runStart >= 0)
            {
                Block(FigureFor(runColor), runStart, Math.Min(column, maxColumns), y);
            }
        }

        foreach (var (color, (geometry, figure)) in figures)
        {
            figure.Dispose();
            context.DrawGeometry(new SolidColorBrush(color, 0.6), null, geometry);
        }
        // The part of the file on screen.
        var lineHeight = _editor.TextArea.TextView.DefaultLineHeight;
        if (lineHeight > 0)
        {
            var top = _editor.VerticalOffset / lineHeight * LineHeight - miniScroll;
            var height = Math.Max(_editor.ViewportHeight / lineHeight * LineHeight, 6);
            context.FillRectangle(new SolidColorBrush(ink, IsPointerOver || _dragging ? 0.16 : 0.09),
                new Rect(0, top, Bounds.Width, height));
        }
    }

    private static void Block(StreamGeometryContext figure, int from, int to, double y)
    {
        var x1 = from * CharWidth;
        var x2 = to * CharWidth;
        figure.BeginFigure(new Point(x1, y), true);
        figure.LineTo(new Point(x2, y));
        figure.LineTo(new Point(x2, y + LineHeight - 0.5));
        figure.LineTo(new Point(x1, y + LineHeight - 0.5));
        figure.EndFigure(true);
    }

    private Color Brush(string key, Color fallback) =>
        this.TryFindResource(key, out var value) && value is ISolidColorBrush brush ? brush.Color : fallback;

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _dragging = true;
        e.Pointer.Capture(this);
        ScrollTo(e.GetPosition(this).Y);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging)
        {
            ScrollTo(e.GetPosition(this).Y);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    /// <summary>Puts the line under the pointer in the middle of the code.</summary>
    private void ScrollTo(double y)
    {
        if (_editor is null || _document is null)
        {
            return;
        }

        var lineHeight = _editor.TextArea.TextView.DefaultLineHeight;
        var range = _editor.ExtentHeight - _editor.ViewportHeight;
        if (lineHeight <= 0 || range <= 0)
        {
            return;
        }

        var lines = _document.LineCount;
        double offset;
        if (lines * LineHeight > Bounds.Height)
        {
            // The minimap scrolls too: the pointer's share of the strip is the share of the file.
            offset = Math.Clamp(y / Bounds.Height, 0, 1) * range;
        }
        else
        {
            var line = (y + MiniScroll(lines)) / LineHeight;
            offset = line * lineHeight - _editor.ViewportHeight / 2;
        }

        // Not ScrollToVerticalOffset: in AvaloniaEdit 12 it only applies the template.
        _scroll ??= _editor.FindDescendantOfType<ScrollViewer>();
        if (_scroll is not null)
        {
            _scroll.Offset = new Vector(_scroll.Offset.X, Math.Clamp(offset, 0, range));
        }
    }
}
