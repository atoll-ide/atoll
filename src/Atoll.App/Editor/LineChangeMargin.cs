using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Atoll.Core.Editing;

namespace Atoll.App.Editor;

/// <summary>
/// A thin strip next to the line numbers, as in VS Code: a green bar by added lines, an accent bar by
/// changed ones, a red wedge between lines where lines were deleted. Empty space without marks, so the
/// code does not move when they appear.
/// </summary>
public sealed class LineChangeMargin : AbstractMargin
{
    private const double MarginWidth = 6;
    private const double BarWidth = 3;

    private EditorDocument? _document;

    public IBrush AddedBrush { get; set; } = new SolidColorBrush(Color.Parse("#73C991"));
    public IBrush ModifiedBrush { get; set; } = new SolidColorBrush(Color.Parse("#7B93FF"));
    public IBrush DeletedBrush { get; set; } = new SolidColorBrush(Color.Parse("#F48771"));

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
                _document.GutterChanged -= InvalidateVisual;
            }

            _document = value;
            if (_document is not null)
            {
                _document.GutterChanged += InvalidateVisual;
            }

            InvalidateVisual();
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

    public override void Render(DrawingContext context)
    {
        if (TextView is not { VisualLinesValid: true } textView || _document is null)
        {
            return;
        }

        // Kind by 0-based line for the visible part only; deletions are marks above a line.
        var kinds = new Dictionary<int, LineChangeKind>();
        var deletedAbove = new HashSet<int>();
        var visible = textView.VisualLines;
        if (visible.Count == 0)
        {
            return;
        }

        var first = visible[0].FirstDocumentLine.LineNumber - 1;
        var last = visible[^1].LastDocumentLine.LineNumber - 1;
        foreach (var change in _document.LineChanges)
        {
            if (change.Kind == LineChangeKind.Deleted)
            {
                if (change.StartLine >= first && change.StartLine <= last + 1)
                {
                    deletedAbove.Add(change.StartLine);
                }

                continue;
            }

            var from = Math.Max(change.StartLine, first);
            var to = Math.Min(change.StartLine + change.LineCount - 1, last);
            for (var line = from; line <= to; line++)
            {
                kinds[line] = change.Kind;
            }
        }

        if (kinds.Count == 0 && deletedAbove.Count == 0)
        {
            return;
        }

        var scroll = textView.ScrollOffset.Y;
        foreach (var visualLine in visible)
        {
            var line = visualLine.FirstDocumentLine.LineNumber - 1;
            var top = visualLine.VisualTop - scroll;
            if (kinds.TryGetValue(line, out var kind))
            {
                context.FillRectangle(kind == LineChangeKind.Added ? AddedBrush : ModifiedBrush,
                    new Rect(1, top, BarWidth, visualLine.Height));
            }

            if (deletedAbove.Contains(line))
            {
                DrawWedge(context, top);
            }
        }

        // Deleted at the very end of the file: the wedge goes under the last line.
        if (deletedAbove.Contains(last + 1) && visible[^1].LastDocumentLine.LineNumber == textView.Document?.LineCount)
        {
            DrawWedge(context, visible[^1].VisualTop - scroll + visible[^1].Height);
        }
    }

    private void DrawWedge(DrawingContext context, double y)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(0, y - 4), true);
            g.LineTo(new Point(MarginWidth, y));
            g.LineTo(new Point(0, y + 4));
            g.EndFigure(true);
        }

        context.DrawGeometry(DeletedBrush, null, geometry);
    }
}
