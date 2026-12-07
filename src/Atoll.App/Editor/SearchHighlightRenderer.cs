using System.Collections.Generic;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Atoll.App.Editor;

/// <summary>
/// Draws find-in-file matches behind the text. Only matches inside the visible lines are drawn,
/// so thousands of matches in a big file cost nothing while scrolling.
/// </summary>
public sealed class SearchHighlightRenderer : IBackgroundRenderer
{
    /// <summary>Matches sorted by offset.</summary>
    public List<(int Offset, int Length)> Matches { get; } = new();

    /// <summary>Index of the current match in <see cref="Matches"/>, or -1.</summary>
    public int Current { get; set; } = -1;

    public IBrush MatchBrush { get; set; } = new SolidColorBrush(Color.FromArgb(0x40, 0x7B, 0x93, 0xFF));
    public IBrush CurrentBrush { get; set; } = new SolidColorBrush(Color.FromArgb(0x90, 0x7B, 0x93, 0xFF));

    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Matches.Count == 0 || !textView.VisualLinesValid)
        {
            return;
        }

        var lines = textView.VisualLines;
        if (lines.Count == 0)
        {
            return;
        }

        var visibleStart = lines[0].FirstDocumentLine.Offset;
        var visibleEnd = lines[^1].LastDocumentLine.EndOffset;

        for (var i = FirstEndingAfter(visibleStart); i < Matches.Count && Matches[i].Offset <= visibleEnd; i++)
        {
            var (offset, length) = Matches[i];
            var segment = new TextSegment { StartOffset = offset, Length = length };
            var brush = i == Current ? CurrentBrush : MatchBrush;
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment, false))
            {
                drawingContext.DrawRectangle(brush, null, rect, 2, 2);
            }
        }
    }

    /// <summary>Binary search: first match whose end is at or after the given offset.</summary>
    private int FirstEndingAfter(int offset)
    {
        int lo = 0, hi = Matches.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (Matches[mid].Offset + Matches[mid].Length < offset)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }
}
