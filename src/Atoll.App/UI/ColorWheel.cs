using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Atoll.App.Theme;

namespace Atoll.App.UI;

/// <summary>
/// HSV color wheel: angle picks the hue (red on the right, clockwise),
/// distance from the center picks the saturation (white in the middle).
/// Brightness is not shown on the wheel at all: it always draws pure, fully bright colors.
/// </summary>
public sealed class ColorWheel : Control
{
    private const int Segments = 360;

    private static readonly IBrush[] HueBrushes = CreateHueBrushes();

    // White in the center fading to transparent at the edge: exactly HSV saturation.
    private static readonly IBrush SaturationBrush = new RadialGradientBrush
    {
        GradientStops =
        {
            new GradientStop(Color.FromArgb(255, 255, 255, 255), 0),
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 1)
        }
    };

    private static readonly IPen RimPen = new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0, 0, 0)), 1);
    private static readonly IPen SelectorInnerPen = new Pen(Brushes.White, 2.5);
    private static readonly IPen SelectorOuterPen = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), 1);

    private StreamGeometry[]? _wedges;
    private Point _wedgeCenter;
    private double _wedgeRadius;
    private bool _dragging;

    public double Hue { get; private set; }
    public double Saturation { get; private set; }
    public double Value { get; private set; } = 1;

    /// <summary>Raised when the user moves the selector.</summary>
    public event Action? Changed;

    public ColorWheel()
    {
        Width = 200;
        Height = 200;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public void SetHsv(double hue, double saturation, double value)
    {
        Hue = hue;
        Saturation = saturation;
        Value = value;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        // Transparent background makes the whole square hit-testable.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        var (center, radius) = Geometry();
        if (radius <= 0)
        {
            return;
        }

        EnsureWedges(center, radius);
        for (var i = 0; i < Segments; i++)
        {
            context.DrawGeometry(HueBrushes[i], null, _wedges![i]);
        }

        context.DrawEllipse(SaturationBrush, null, center, radius, radius);

        // The wheel always shows pure colors at full brightness; brightness is shown in the preview swatch.
        context.DrawEllipse(null, RimPen, center, radius, radius);

        var angle = Hue * Math.PI / 180;
        var selector = new Point(
            center.X + Math.Cos(angle) * Saturation * radius,
            center.Y + Math.Sin(angle) * Saturation * radius);
        var selectedBrush = new SolidColorBrush(Hsv.ToColor(Hue, Saturation, 1));
        context.DrawEllipse(selectedBrush, SelectorInnerPen, selector, 8, 8);
        context.DrawEllipse(null, SelectorOuterPen, selector, 9.5, 9.5);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _dragging = true;
        e.Pointer.Capture(this);
        Pick(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging)
        {
            Pick(e.GetPosition(this));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
    }

    private void Pick(Point p)
    {
        var (center, radius) = Geometry();
        if (radius <= 0)
        {
            return;
        }

        var dx = p.X - center.X;
        var dy = p.Y - center.Y;

        Hue = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
        Saturation = Math.Clamp(Math.Sqrt(dx * dx + dy * dy) / radius, 0, 1);

        InvalidateVisual();
        Changed?.Invoke();
    }

    private (Point Center, double Radius) Geometry()
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        return (new Point(Bounds.Width / 2, Bounds.Height / 2), size / 2 - 11);
    }

    private void EnsureWedges(Point center, double radius)
    {
        if (_wedges is not null && _wedgeCenter == center && Math.Abs(_wedgeRadius - radius) < 0.01)
        {
            return;
        }

        _wedges = new StreamGeometry[Segments];
        // Slight overlap hides anti-aliasing seams between neighbouring wedges.
        const double halfWidth = 0.5 + 0.35;
        for (var i = 0; i < Segments; i++)
        {
            var a0 = (i - halfWidth) * Math.PI / 180;
            var a1 = (i + halfWidth) * Math.PI / 180;

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(center, true);
                ctx.LineTo(new Point(center.X + Math.Cos(a0) * radius, center.Y + Math.Sin(a0) * radius));
                ctx.LineTo(new Point(center.X + Math.Cos(a1) * radius, center.Y + Math.Sin(a1) * radius));
                ctx.EndFigure(true);
            }

            _wedges[i] = geometry;
        }

        _wedgeCenter = center;
        _wedgeRadius = radius;
    }

    private static IBrush[] CreateHueBrushes()
    {
        var brushes = new IBrush[Segments];
        for (var i = 0; i < Segments; i++)
        {
            brushes[i] = new ImmutableSolidColorBrush(Hsv.ToColor(i, 1, 1));
        }

        return brushes;
    }
}
