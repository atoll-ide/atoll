using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using GitPlugin.Rows;
using GitPlugin.Core;

namespace GitPlugin.Views;

/// <summary>
/// Draws the commit graph for one history row: the lines passing through the row and the commit dot.
/// Takes its data from the DataContext (<see cref="CommitRow"/>). Rows are drawn independently,
/// so the list stays virtualized and fast with thousands of commits.
/// </summary>
public sealed class GraphCell : Control
{
    public const double LaneWidth = 14;
    private const double DotRadius = 4;

    private CommitRow? _row;

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        _row = DataContext as CommitRow;
        Width = _row?.GraphWidth ?? 0;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_row?.Graph is not { } graph)
        {
            return;
        }

        var height = Bounds.Height;
        foreach (var s in graph.Segments)
        {
            var pen = new Pen(GitColors.Lanes[s.Color % GitColors.Lanes.Length], 1.6, lineCap: PenLineCap.Round);
            var from = new Point(X(s.FromLane), Y(s.FromY, height));
            var to = new Point(X(s.ToLane), Y(s.ToY, height));

            if (s.FromLane == s.ToLane)
            {
                context.DrawLine(pen, from, to);
                continue;
            }

            // Soft S-curve between lanes.
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                var midY = (from.Y + to.Y) / 2;
                g.BeginFigure(from, false);
                g.CubicBezierTo(new Point(from.X, midY), new Point(to.X, midY), to);
                g.EndFigure(false);
            }
            context.DrawGeometry(null, pen, geometry);
        }

        var center = new Point(X(graph.NodeLane), height / 2);
        var nodeBrush = GitColors.Lanes[graph.NodeColor % GitColors.Lanes.Length];
        if (_row.Commit.IsHead)
        {
            // "You are here": a ring around the dot.
            context.DrawEllipse(null, new Pen(nodeBrush, 1.6), center, DotRadius + 3, DotRadius + 3);
        }

        var ring = this.TryFindResource("Ide.IslandBg", out var bg) && bg is IBrush b ? b : Brushes.Black;
        context.DrawEllipse(nodeBrush, new Pen(ring, 1.5), center, DotRadius, DotRadius);
    }

    private static double X(int lane) => LaneWidth / 2 + lane * LaneWidth + 2;

    private static double Y(GraphY y, double height) => y switch
    {
        GraphY.Top => 0,
        GraphY.Center => height / 2,
        _ => height
    };
}
