using System;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;

namespace Atoll.App.Editor;

/// <summary>
/// The folding gutter in the islands style (instead of AvaloniaEdit's boxes with +/− and tree lines):
/// a thin chevron at the line where a block starts — "⌄" open, "›" folded. Open blocks show their
/// chevron only while the mouse is over the editor; folded ones always do. Click toggles.
/// The margin stays in the gutter for every tab; without folding (a large file, a diff) it is empty space,
/// so the code does not move sideways between tabs.
/// </summary>
public sealed class ChevronFoldingMargin : AbstractMargin
{
    private const double MarginWidth = 16;
    private const double Size = 4; // half the chevron's width

    private FoldingManager? _manager;
    private bool _showOpen;
    private int _hoverLine = -1;

    public ChevronFoldingMargin()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    /// <summary>The folding of the current document, or null: then the margin is only a gap.</summary>
    public FoldingManager? Manager
    {
        get => _manager;
        set
        {
            _manager = value;
            _hoverLine = -1;
            Cursor = value is null ? Cursor.Default : new Cursor(StandardCursorType.Hand);
            InvalidateVisual();
        }
    }

    public IBrush Brush { get; set; } = Brushes.Gray;

    public IBrush HoverBrush { get; set; } = Brushes.White;

    /// <summary>Show the chevrons of open blocks too (the mouse is over the editor).</summary>
    public bool ShowOpen
    {
        get => _showOpen;
        set
        {
            if (_showOpen != value)
            {
                _showOpen = value;
                InvalidateVisual();
            }
        }
    }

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

    protected override Size MeasureOverride(Size availableSize) => new(MarginWidth, 0);

    /// <summary>The first block that starts on a visual line, or null.</summary>
    private FoldingSection? FoldingOn(VisualLine line)
    {
        if (_manager is null)
        {
            return null;
        }

        var folding = _manager.GetNextFolding(line.FirstDocumentLine.Offset);
        return folding is not null && folding.StartOffset <= line.LastDocumentLine.EndOffset ? folding : null;
    }

    public override void Render(DrawingContext context)
    {
        // Transparent background: the whole strip takes the mouse, not only the chevrons.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (TextView is not { VisualLinesValid: true } textView)
        {
            return;
        }

        foreach (var line in textView.VisualLines)
        {
            if (FoldingOn(line) is not { } folding || (!folding.IsFolded && !ShowOpen))
            {
                continue;
            }

            var hovered = line.FirstDocumentLine.LineNumber == _hoverLine;
            var pen = new Pen(hovered || folding.IsFolded ? HoverBrush : Brush, 1.4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var x = MarginWidth / 2;
            var y = line.VisualTop - textView.ScrollOffset.Y + line.Height / 2;

            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                if (folding.IsFolded)
                {
                    // ›
                    g.BeginFigure(new Point(x - Size / 2, y - Size), false);
                    g.LineTo(new Point(x + Size / 2, y));
                    g.LineTo(new Point(x - Size / 2, y + Size));
                }
                else
                {
                    // ⌄
                    g.BeginFigure(new Point(x - Size, y - Size / 2), false);
                    g.LineTo(new Point(x, y + Size / 2));
                    g.LineTo(new Point(x + Size, y - Size / 2));
                }

                g.EndFigure(false);
            }

            context.DrawGeometry(null, pen, geometry);
        }
    }

    private VisualLine? LineAt(PointerEventArgs e)
    {
        if (TextView is not { VisualLinesValid: true } textView)
        {
            return null;
        }

        var y = e.GetPosition(this).Y + textView.ScrollOffset.Y;
        return textView.GetVisualLineFromVisualTop(y);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var line = LineAt(e) is { } visual && FoldingOn(visual) is not null ? visual.FirstDocumentLine.LineNumber : -1;
        if (line != _hoverLine)
        {
            _hoverLine = line;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hoverLine = -1;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || LineAt(e) is not { } line || FoldingOn(line) is not { } folding)
        {
            return;
        }

        folding.IsFolded = !folding.IsFolded;
        e.Handled = true;
        InvalidateVisual();
    }
}
