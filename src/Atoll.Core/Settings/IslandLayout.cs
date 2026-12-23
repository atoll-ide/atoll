using System;

namespace Atoll.Core.Settings;

/// <summary>
/// How the side islands share the window's width with the editor. The editor keeps <see cref="MinEditor"/>:
/// first the islands get narrower, then one of them folds, and both come back when there is room again.
/// The widths and the open islands the user chose are the input and are never changed here.
/// </summary>
public static class IslandLayout
{
    /// <summary>Below this the code is a column of fragments and the settings do not fit.</summary>
    public const double MinEditor = 420;

    /// <summary>The same for two halves side by side.</summary>
    public const double MinTwoEditors = 640;

    public const double MinLeft = 200;
    public const double MinRight = 260;

    /// <summary>Between an island and the editor.</summary>
    public const double Splitter = 4;

    /// <param name="Left">The left island's width; 0 — folded.</param>
    /// <param name="Right">The right island's width; 0 — folded.</param>
    public readonly record struct Widths(double Left, double Right);

    /// <param name="available">The width for both islands and the editor (without the icon bars).</param>
    /// <param name="left">The width the user gave the left island; 0 — they folded it.</param>
    /// <param name="right">The same for the right one.</param>
    /// <param name="keepRight">The user opened the right island last: when only one fits, it stays, not the left one.</param>
    /// <param name="minEditor">What the editor keeps: more when it is split.</param>
    public static Widths Fit(double available, double left, double right, bool keepRight, double minEditor = MinEditor)
    {
        if (left <= 0 && right <= 0)
        {
            return default;
        }

        if (left > 0 && right > 0)
        {
            var room = available - minEditor - 2 * Splitter;
            if (left + right <= room)
            {
                return new Widths(left, right);
            }

            var minLeft = Math.Min(left, MinLeft);
            var minRight = Math.Min(right, MinRight);
            if (minLeft + minRight <= room)
            {
                // Each gives up the same share of what it has above its minimum.
                var share = (room - minLeft - minRight) / (left + right - minLeft - minRight);
                return new Widths(minLeft + (left - minLeft) * share, minRight + (right - minRight) * share);
            }

            (left, right) = keepRight ? (0d, right) : (left, 0d);
        }

        // One island always stays: the user asked for it, and the window's own minimum leaves room for the editor.
        var alone = available - minEditor - Splitter;
        return left > 0
            ? new Widths(Math.Clamp(alone, Math.Min(left, MinLeft), left), 0)
            : new Widths(0, Math.Clamp(alone, Math.Min(right, MinRight), right));
    }
}
