using System;
using Avalonia;
using Avalonia.Controls;

namespace Atoll.App.UI;

/// <summary>
/// A text and its buttons: next to each other while the text keeps a readable width, else the buttons go
/// under it. The first child is the text, the second one the buttons.
/// </summary>
public sealed class SideBySide : Panel
{
    private const double GapBelow = 8;
    private bool _below;

    public SideBySide(Control main, Control side, double minMain = 260)
    {
        MinMain = minMain;
        Children.Add(main);
        Children.Add(side);
    }

    /// <summary>With less than this left for the text, the buttons go below.</summary>
    public double MinMain { get; }

    public double Gap { get; init; } = 16;

    protected override Size MeasureOverride(Size availableSize)
    {
        var (main, side) = (Children[0], Children[1]);
        side.Measure(Size.Infinity);
        var beside = side.DesiredSize;
        var room = availableSize.Width - beside.Width - Gap;
        _below = beside.Width > 0 && room < MinMain;
        if (!_below)
        {
            main.Measure(availableSize.WithWidth(Math.Max(0, beside.Width > 0 ? room : availableSize.Width)));
            return new Size(main.DesiredSize.Width + (beside.Width > 0 ? Gap + beside.Width : 0), Math.Max(main.DesiredSize.Height, beside.Height));
        }

        main.Measure(availableSize);
        side.Measure(availableSize); // buttons in a WrapPanel take several lines when they must
        return new Size(Math.Max(main.DesiredSize.Width, side.DesiredSize.Width), main.DesiredSize.Height + GapBelow + side.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (main, side) = (Children[0], Children[1]);
        if (_below)
        {
            main.Arrange(new Rect(0, 0, finalSize.Width, main.DesiredSize.Height));
            side.Arrange(new Rect(0, main.DesiredSize.Height + GapBelow, finalSize.Width, side.DesiredSize.Height));
        }
        else
        {
            var width = side.DesiredSize.Width;
            main.Arrange(new Rect(0, 0, Math.Max(0, finalSize.Width - (width > 0 ? width + Gap : 0)), finalSize.Height));
            side.Arrange(new Rect(finalSize.Width - width, 0, width, finalSize.Height));
        }

        return finalSize;
    }
}
