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
    private double _grab;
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

    /// <summary>The code's scroll position and range, from its TextView (in step with what is drawn, folding and wrapping included).</summary>
    private (double Scroll, double Viewport, double Range)? Metrics()
    {
        if (_editor is null)
        {
            return null;
        }

        var view = _editor.TextArea.TextView;
        var viewport = view.Bounds.Height;
        return (view.ScrollOffset.Y, viewport, Math.Max(0, view.DocumentHeight - viewport));
    }

    /// <summary>How far the minimap itself is scrolled: in step with the code when the file is taller than it.</summary>
    private double MiniScroll(int lines)
    {
        var room = lines * LineHeight - Bounds.Height;
        return room > 0 && Metrics() is { Range: > 0 } m ? Math.Clamp(m.Scroll / m.Range, 0, 1) * room : 0;
    }

    /// <summary>The line (from 1, with the scrolled-away fraction) at a vertical position of the code.</summary>
    private double LineAt(double visualTop)
    {
        var view = _editor!.TextArea.TextView;
        var line = view.GetDocumentLineByVisualTop(Math.Max(0, visualTop));
        if (line is null)
        {
            return 1;
        }

        var top = view.GetVisualTopByDocumentLine(line.LineNumber);
        var height = view.DefaultLineHeight;
        return line.LineNumber + (height > 0 ? Math.Clamp((visualTop - top) / height, 0, 1) : 0);
    }

    /// <summary>The box of the code on screen, in the minimap's coordinates.</summary>
    private (double Top, double Height)? ViewportBox(int lines, double miniScroll)
    {
        if (Metrics() is not { } m)
        {
            return null;
        }

        var first = LineAt(m.Scroll);
        var last = Math.Min(LineAt(m.Scroll + m.Viewport), lines + 1);
        return ((first - 1) * LineHeight - miniScroll, Math.Max((last - first) * LineHeight, 6));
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
        if (ViewportBox(lines, miniScroll) is { } box)
        {
            context.FillRectangle(new SolidColorBrush(ink, IsPointerOver || _dragging ? 0.16 : 0.09),
                new Rect(0, box.Top, Bounds.Width, box.Height));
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
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _document is null)
        {
            return;
        }

        // Like a scroll bar's thumb: grabbed, the box stays under the pointer; a click beside it centers it there.
        var y = e.GetPosition(this).Y;
        var lines = _document.LineCount;
        var box = ViewportBox(lines, MiniScroll(lines));
        _grab = box is { } b && y >= b.Top && y <= b.Top + b.Height ? y - b.Top : (box?.Height ?? 0) / 2;
        _dragging = true;
        e.Pointer.Capture(this);
        ScrollBoxTo(y - _grab);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging)
        {
            ScrollBoxTo(e.GetPosition(this).Y - _grab);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    /// <summary>Scrolls the code so that the box's top comes to <paramref name="top"/> in the minimap.</summary>
    private void ScrollBoxTo(double top)
    {
        if (_editor is null || _document is null || Metrics() is not { Range: > 0 } m)
        {
            return;
        }

        var lines = _document.LineCount;
        var view = _editor.TextArea.TextView;
        double offset;
        if (lines * LineHeight > Bounds.Height)
        {
            // The minimap scrolls too: the box moves over the free height of the strip as the code goes from top to end.
            var free = Bounds.Height - (ViewportBox(lines, MiniScroll(lines))?.Height ?? 0);
            offset = free > 0 ? Math.Clamp(top / free, 0, 1) * m.Range : 0;
        }
        else
        {
            var line = Math.Clamp((int)Math.Round(top / LineHeight) + 1, 1, lines);
            offset = view.GetVisualTopByDocumentLine(line);
        }

        // Not ScrollToVerticalOffset: in AvaloniaEdit 12 it only applies the template.
        _scroll ??= _editor.FindDescendantOfType<ScrollViewer>();
        if (_scroll is not null)
        {
            _scroll.Offset = new Vector(_scroll.Offset.X, Math.Clamp(offset, 0, m.Range));
        }
    }}
