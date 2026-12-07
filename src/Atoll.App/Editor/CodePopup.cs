using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using AvaloniaEdit.Rendering;

namespace Atoll.App.Editor;

/// <summary>Placing islands over the code (hover, parameter hints) next to a line of the editor.</summary>
public static class CodePopup
{
    /// <summary>
    /// Opens the popup above the line at <paramref name="lineTop"/> (text view coordinates), or below it
    /// when there is not enough room above inside the editor. Avalonia itself only keeps popups on the
    /// screen, so without this a hover on the first lines would cover the window title.
    /// </summary>
    public static void OpenAtLine(Popup popup, TextView textView, Point lineTop, double shiftLeft)
    {
        var height = 0.0;
        if (popup.Child is { } child)
        {
            child.Measure(new Size(textView.Bounds.Width, double.PositiveInfinity));
            height = child.DesiredSize.Height;
        }

        var above = lineTop.Y >= height;
        popup.PlacementTarget = textView;
        popup.PlacementRect = new Rect(Math.Max(0, lineTop.X - shiftLeft), lineTop.Y, 1, textView.DefaultLineHeight);
        popup.Placement = PlacementMode.AnchorAndGravity;
        popup.PlacementAnchor = above ? PopupAnchor.TopLeft : PopupAnchor.BottomLeft;
        popup.PlacementGravity = above ? PopupGravity.TopRight : PopupGravity.BottomRight;
        popup.IsOpen = false; // re-place when it was already open somewhere else
        popup.IsOpen = true;
    }
}
