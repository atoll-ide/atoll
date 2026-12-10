using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Atoll.Sdk;
using Atoll.Sdk.UI;

namespace Atoll.App.Editor;

/// <summary>Whole-line backgrounds from plugins (merge conflicts: ours, theirs, base, marker lines).</summary>
public sealed class LineHighlightRenderer : IBackgroundRenderer
{
    public EditorDocument? Source { get; set; }

    public Color Ours { get; set; } = Color.Parse("#7B93FF");
    public Color Theirs { get; set; } = Color.Parse("#73C991");
    public Color Base { get; set; } = Color.Parse("#808080");

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Source is not { } source || !textView.VisualLinesValid || textView.VisualLines.Count == 0)
        {
            return;
        }

        var first = textView.VisualLines[0].FirstDocumentLine.LineNumber - 1;
        var last = textView.VisualLines[^1].LastDocumentLine.LineNumber - 1;
        var kinds = new Dictionary<int, LineHighlightKind>();
        foreach (var highlight in source.LineHighlights)
        {
            for (var line = Math.Max(first, highlight.StartLine); line <= Math.Min(last, highlight.StartLine + highlight.LineCount - 1); line++)
            {
                kinds[line] = highlight.Kind;
            }
        }

        if (kinds.Count == 0)
        {
            return;
        }

        var scroll = textView.ScrollOffset.Y;
        var width = Math.Max(textView.Bounds.Width, textView.DocumentHeight > 0 ? textView.Bounds.Width : 0);
        foreach (var visualLine in textView.VisualLines)
        {
            if (!kinds.TryGetValue(visualLine.FirstDocumentLine.LineNumber - 1, out var kind))
            {
                continue;
            }

            var (color, alpha) = kind switch
            {
                LineHighlightKind.Ours => (Ours, 0x2E),
                LineHighlightKind.Theirs => (Theirs, 0x2E),
                LineHighlightKind.Base => (Base, 0x22),
                _ => (Ours, 0x5A),
            };
            if (kind == LineHighlightKind.Marker)
            {
                // A marker line takes the color of the side it opens or closes (set by the next/previous block).
                color = kinds.TryGetValue(visualLine.FirstDocumentLine.LineNumber, out var next) && next == LineHighlightKind.Theirs ? Theirs
                    : kinds.TryGetValue(visualLine.FirstDocumentLine.LineNumber - 2, out var previous) && previous == LineHighlightKind.Theirs ? Theirs
                    : Ours;
            }

            drawingContext.FillRectangle(new SolidColorBrush(Color.FromArgb((byte)alpha, color.R, color.G, color.B)),
                new Rect(0, visualLine.VisualTop - scroll, width, visualLine.Height));
        }
    }
}

/// <summary>
/// Small buttons at the end of lines (merge conflicts: "Взять моё | Взять их | Оба | Сравнить"). A layer
/// over the text: the buttons are real controls placed after the line's text, moved on scroll.
/// </summary>
public sealed class LineActionsLayer : Canvas
{
    private readonly TextView _textView;
    private readonly List<(LineActions Actions, Control View)> _views = new();
    private EditorDocument? _source;

    public LineActionsLayer(TextView textView)
    {
        _textView = textView;
        ClipToBounds = true;
        textView.VisualLinesChanged += (_, _) => Arrange();
        textView.ScrollOffsetChanged += (_, _) => Arrange();
    }

    public IBrush ButtonBackground { get; set; } = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80));

    public EditorDocument? Source
    {
        get => _source;
        set
        {
            if (ReferenceEquals(_source, value))
            {
                return;
            }

            if (_source is not null)
            {
                _source.DecorationsChanged -= Rebuild;
            }

            _source = value;
            if (_source is not null)
            {
                _source.DecorationsChanged += Rebuild;
            }

            Rebuild();
        }
    }

    private void Rebuild()
    {
        Children.Clear();
        _views.Clear();
        foreach (var actions in _source?.LineActions ?? [])
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            foreach (var button in actions.Buttons)
            {
                var b = new Button
                {
                    Content = button.Title,
                    Classes = { "flat", "small" },
                    Padding = new Thickness(6, 0),
                    MinHeight = 0,
                    Background = ButtonBackground,
                    VerticalAlignment = VerticalAlignment.Center,
                }.WithFontSize(UiFont.Small);
                ToolTip.SetTip(b, button.ToolTip);
                var run = button.Run;
                b.Click += (_, e) =>
                {
                    e.Handled = true;
                    run();
                };
                row.Children.Add(b);
            }

            Children.Add(row);
            _views.Add((actions, row));
        }

        Arrange();
    }

    /// <summary>Puts each row of buttons after the text of its line, or hides it when the line is not visible.</summary>
    private void Arrange()
    {
        if (_views.Count == 0)
        {
            return;
        }

        var document = _textView.Document;
        var valid = _textView.VisualLinesValid;
        foreach (var (actions, view) in _views)
        {
            var lineNumber = actions.Line + 1;
            VisualLine? visualLine = null;
            if (valid && document is not null && lineNumber >= 1 && lineNumber <= document.LineCount)
            {
                visualLine = _textView.VisualLines.FirstOrDefault(v => v.FirstDocumentLine.LineNumber == lineNumber);
            }

            if (visualLine is null)
            {
                view.IsVisible = false;
                continue;
            }

            var textLine = visualLine.TextLines[0];
            var endX = visualLine.GetTextLineVisualXPosition(textLine, visualLine.VisualLengthWithEndOfLineMarker);
            view.IsVisible = true;
            view.Height = Math.Max(16, visualLine.Height - 2);
            view.Measure(Size.Infinity); // the text view arranges its layers but does not measure them
            SetLeft(view, endX - _textView.ScrollOffset.X + 24);
            SetTop(view, visualLine.VisualTop - _textView.ScrollOffset.Y + 1);
        }

        InvalidateArrange();
    }
}
