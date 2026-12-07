using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Atoll.App.Theme;

namespace Atoll.App.UI;

/// <summary>
/// Horizontal brightness bar: black on the left, the fully bright color on the right.
/// Drawn by hand instead of a Slider so dragging follows the pointer exactly.
/// </summary>
public sealed class ValueBar : Control
{
    private const double ThumbRadius = 8;

    private static readonly IPen BorderPen = new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0, 0, 0)), 1);
    private static readonly IPen ThumbInnerPen = new Pen(Brushes.White, 2.5);
    private static readonly IPen ThumbOuterPen = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), 1);

    private bool _dragging;

    public double Hue { get; private set; }
    public double Saturation { get; private set; }
    public double Value { get; private set; } = 1;

    public event Action? Changed;

    public ValueBar()
    {
        Height = 22;
        Cursor = new Cursor(StandardCursorType.Hand);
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
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        var track = Track();
        var gradient = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Colors.Black, 0),
                new GradientStop(Hsv.ToColor(Hue, Saturation, 1), 1)
            }
        };
        var radius = track.Height / 2;
        context.DrawRectangle(gradient, BorderPen, track, radius, radius);

        var x = track.X + Value * track.Width;
        var thumb = new Point(x, Bounds.Height / 2);
        context.DrawEllipse(new SolidColorBrush(Hsv.ToColor(Hue, Saturation, Value)), ThumbInnerPen, thumb, ThumbRadius, ThumbRadius);
        context.DrawEllipse(null, ThumbOuterPen, thumb, ThumbRadius + 1.5, ThumbRadius + 1.5);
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
        var track = Track();
        if (track.Width <= 0)
        {
            return;
        }

        Value = Math.Clamp((p.X - track.X) / track.Width, 0, 1);
        InvalidateVisual();
        Changed?.Invoke();
    }

    /// <summary>The gradient strip, inset so the thumb never gets clipped at the ends.</summary>
    private Rect Track()
    {
        const double inset = ThumbRadius + 2;
        var height = 12.0;
        return new Rect(inset, (Bounds.Height - height) / 2, Math.Max(0, Bounds.Width - inset * 2), height);
    }
}
