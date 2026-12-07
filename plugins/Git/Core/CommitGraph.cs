using System.Collections.Generic;

namespace GitPlugin.Core;

/// <summary>Vertical position inside a row: top edge, node center, bottom edge.</summary>
public enum GraphY
{
    Top,
    Center,
    Bottom
}

/// <summary>A line inside one row from (FromLane, FromY) to (ToLane, ToY). Color is an index into a palette.</summary>
public sealed record GraphSegment(int FromLane, GraphY FromY, int ToLane, GraphY ToY, int Color);

/// <summary>What to draw for one commit row: the node and the lines passing through the row.</summary>
public sealed record GraphRow(int NodeLane, int NodeColor, IReadOnlyList<GraphSegment> Segments, int LaneCount);

/// <summary>
/// Lays out the commit graph like IDE git logs do. Input: commits in topological order (children
/// before parents). Each "lane" is a column that waits for a particular commit. A commit takes the
/// leftmost lane that waits for it (other waiting lanes join it); its first parent continues in the same
/// lane and color, other parents (merges) go to existing or new lanes. Lanes are reused but never
/// shifted, so passing lines stay straight.
/// </summary>
public static class CommitGraph
{
    public const int PaletteSize = 8;

    public static List<GraphRow> Layout(IReadOnlyList<GitCommit> commits)
    {
        var rows = new List<GraphRow>(commits.Count);
        var lanes = new List<string?>();   // which commit each lane is waiting for
        var colors = new List<int>();      // color of each lane
        var nextColor = 0;

        foreach (var commit in commits)
        {
            // 1. Find the lane of this commit (or open a new one for a branch tip).
            var nodeLane = lanes.IndexOf(commit.Hash);
            if (nodeLane < 0)
            {
                nodeLane = FreeLane(lanes, colors);
                colors[nodeLane] = nextColor++ % PaletteSize;
            }

            var nodeColor = colors[nodeLane];
            var segments = new List<GraphSegment>();

            // 2. Top half: lines coming from the row above.
            for (var j = 0; j < lanes.Count; j++)
            {
                if (lanes[j] is null)
                {
                    continue;
                }

                if (lanes[j] == commit.Hash)
                {
                    // This lane ends here, at our node (several lanes join at merge bases).
                    segments.Add(new GraphSegment(j, GraphY.Top, nodeLane, GraphY.Center, colors[j]));
                }
                else
                {
                    segments.Add(new GraphSegment(j, GraphY.Top, j, GraphY.Bottom, colors[j]));
                }
            }

            // 3. Lanes after this commit: the lanes that joined into the node are free now.
            for (var j = 0; j < lanes.Count; j++)
            {
                if (lanes[j] == commit.Hash)
                {
                    lanes[j] = null;
                }
            }

            // 4. Parents: the first one continues in the node's lane, others go to their lanes.
            for (var p = 0; p < commit.Parents.Count; p++)
            {
                var parent = commit.Parents[p];
                int target;
                var existing = lanes.IndexOf(parent);

                if (p == 0)
                {
                    // The first parent always continues the node's own line, even if another lane
                    // already waits for it: both lines meet at the parent, in the leftmost lane.
                    // This keeps the main line straight on the left, as in git's own graph.
                    target = nodeLane;
                    EnsureLane(lanes, colors, target);
                    lanes[target] = parent;
                    colors[target] = nodeColor;
                }
                else if (existing >= 0)
                {
                    target = existing;
                }
                else
                {
                    target = FreeLane(lanes, colors);
                    lanes[target] = parent;
                    colors[target] = nextColor++ % PaletteSize;
                }

                segments.Add(new GraphSegment(nodeLane, GraphY.Center, target, GraphY.Bottom, colors[target]));
            }

            TrimTrailingFreeLanes(lanes, colors);
            var laneCount = System.Math.Max(lanes.Count, nodeLane + 1);
            foreach (var s in segments)
            {
                laneCount = System.Math.Max(laneCount, System.Math.Max(s.FromLane, s.ToLane) + 1);
            }

            rows.Add(new GraphRow(nodeLane, nodeColor, segments, laneCount));
        }

        return rows;
    }

    private static int FreeLane(List<string?> lanes, List<int> colors)
    {
        var free = lanes.IndexOf(null);
        if (free >= 0)
        {
            return free;
        }

        lanes.Add(null);
        colors.Add(0);
        return lanes.Count - 1;
    }

    private static void EnsureLane(List<string?> lanes, List<int> colors, int index)
    {
        while (lanes.Count <= index)
        {
            lanes.Add(null);
            colors.Add(0);
        }
    }

    private static void TrimTrailingFreeLanes(List<string?> lanes, List<int> colors)
    {
        while (lanes.Count > 0 && lanes[^1] is null)
        {
            lanes.RemoveAt(lanes.Count - 1);
            colors.RemoveAt(colors.Count - 1);
        }
    }
}
