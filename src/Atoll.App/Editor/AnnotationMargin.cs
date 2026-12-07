using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Atoll.Sdk;

namespace Atoll.App.Editor;

/// <summary>
/// The annotation column left of the line numbers (blame, as in JetBrains): a note at the first line
/// of each block, a stripe whose strength shows the age, the full text on hover, a click goes to the
/// plugin. Takes no space when the document has no annotations.
/// </summary>
public sealed class AnnotationMargin : AbstractMargin
{
    private const double MaxColumnWidth = 260;
    private const double Padding = 8;
    private const double StripeWidth = 3;

    private EditorDocument? _document;
    private double _width;
    private LineAnnotation? _hovered;

    public IBrush TextBrush { get; set; } = Brushes.Gray;
    public IBrush HoverTextBrush { get; set; } = Brushes.White;
    public Color StripeColor { get; set; } = Color.Parse("#7B93FF");
    public Typeface Typeface { get; set; } = new("Segoe UI");
    public double FontSize { get; set; } = 12;

    public AnnotationMargin()
    {
        Cursor = new Cursor(StandardCursorType.Hand);

        // Tunnel: the text area handles presses in the gutter itself (line selection) before they bubble here.
        AddHandler(PointerPressedEvent, OnPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>The document of the active tab, or null.</summary>
    public EditorDocument? Source
    {
        get => _document;
        set
        {
            if (ReferenceEquals(_document, value))
            {
                return;
            }

            if (_document is not null)
            {
                _document.GutterChanged -= OnGutterChanged;
            }

            _document = value;
            if (_document is not null)
            {
                _document.GutterChanged += OnGutterChanged;
            }

            OnGutterChanged();
        }
    }

    private IReadOnlyList<LineAnnotation> Items => _document?.Annotations?.Items ?? [];

    private void OnGutterChanged()
    {
        _hovered = null;
        _width = Items.Count == 0 ? 0 : Math.Min(MaxColumnWidth, Items.Max(a => Measure(a.Text)) + Padding * 2 + StripeWidth);
        InvalidateMeasure();
        InvalidateVisual();
    }

    private double Measure(string text) =>
        new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, FontSize, TextBrush).Width;

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null)
        {
            oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
        }

        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null)
        {
            newTextView.VisualLinesChanged += OnVisualLinesChanged;
        }

        InvalidateVisual();
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override Size MeasureOverride(Size availableSize) => new(_width, 0);

    /// <summary>The annotation of a 0-based line (annotations are sorted by line, as blame gives them).</summary>
    private LineAnnotation? At(int line)
    {
        var items = Items;
        int lo = 0, hi = items.Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            var item = items[mid];
            if (line < item.StartLine)
            {
                hi = mid - 1;
            }
            else if (line >= item.StartLine + Math.Max(1, item.LineCount))
            {
                lo = mid + 1;
            }
            else
            {
                return item;
            }
        }

        return null;
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_width == 0 || TextView is not { VisualLinesValid: true } textView)
        {
            return;
        }

        var scroll = textView.ScrollOffset.Y;
        LineAnnotation? previous = null;
        foreach (var visualLine in textView.VisualLines)
        {
            var line = visualLine.FirstDocumentLine.LineNumber - 1;
            var annotation = At(line);
            var top = visualLine.VisualTop - scroll;
            if (annotation is null)
            {
                previous = null;
                continue;
            }

            var stripe = StripeColor;
            var alpha = (byte)(40 + (1 - Math.Clamp(annotation.Age, 0, 1)) * 170);
            context.FillRectangle(new SolidColorBrush(Color.FromArgb(alpha, stripe.R, stripe.G, stripe.B)),
                new Rect(0, top, StripeWidth, visualLine.Height));

            // The note once per block (and again at the top when the block starts above the view).
            if (!ReferenceEquals(annotation, previous))
            {
                var brush = ReferenceEquals(annotation, _hovered) ? HoverTextBrush : TextBrush;
                var text = new FormattedText(annotation.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, FontSize, brush)
                {
                    MaxTextWidth = Math.Max(1, _width - Padding * 2 - StripeWidth),
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis,
                };
                context.DrawText(text, new Point(StripeWidth + Padding, top + (visualLine.Height - text.Height) / 2));
            }

            previous = annotation;
        }
    }

    private LineAnnotation? Under(Point point)
    {
        if (TextView is not { VisualLinesValid: true } textView)
        {
            return null;
        }

        var visualLine = textView.GetVisualLineFromVisualTop(point.Y + textView.ScrollOffset.Y);
        return visualLine is null ? null : At(visualLine.FirstDocumentLine.LineNumber - 1);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var annotation = Under(e.GetPosition(this));
        if (ReferenceEquals(annotation, _hovered))
        {
            return;
        }

        _hovered = annotation;

        // The tooltip opens with its usual delay and follows the block under the mouse; it is not forced
        // open, or it would appear under the pointer and take the click.
        ToolTip.SetTip(this, annotation?.ToolTip);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hovered = null;
        ToolTip.SetIsOpen(this, false);
        InvalidateVisual();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Under(e.GetPosition(this)) is { } annotation && _document?.Annotations?.Clicked is { } clicked)
        {
            e.Handled = true;
            clicked(annotation);
        }
    }
}
