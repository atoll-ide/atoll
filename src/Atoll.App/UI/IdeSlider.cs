using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Atoll.App.UI;

/// <summary>
/// Hand-drawn slider in the IDE style. Either a thin track filled with the accent color,
/// or (when <see cref="TrackBrush"/> is set) a thicker gradient track, e.g. a rainbow for hue.
/// Drawn by hand so it follows the theme and the pointer exactly.
/// </summary>
public sealed class IdeSlider : Control
{
    private const double ThumbRadius = 7;

    private static readonly IPen ThumbRing = new Pen(Brushes.White, 2);
    private static readonly IPen ThumbShadow = new Pen(new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)), 1);

    private double _value;
    private bool _dragging;
    private Color _accent = Color.Parse("#7B93FF");
    private Color _track = Color.Parse("#3A3B46");

    public double Minimum { get; init; }
    public double Maximum { get; init; } = 100;

    public double Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, Minimum, Maximum);
            if (clamped == _value) return;
            _value = clamped;
            InvalidateVisual();
        }
    }

    /// <summary>Optional gradient for the whole track. Re-evaluated on every render.</summary>
    public Func<IBrush>? TrackBrush { get; init; }

    /// <summary>Optional thumb color for a value (e.g. the hue under the thumb).</summary>
    public Func<double, Color>? ThumbColor { get; init; }

    /// <summary>Raised only when the user drags or clicks.</summary>
    public event Action? Changed;

    public IdeSlider()
    {
        Height = 24;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    /// <summary>Called by the theme panel after every theme change.</summary>
    public void SetColors(Color accent, Color track)
    {
        _accent = accent;
        _track = track;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        var gradient = TrackBrush?.Invoke();
        var trackHeight = gradient is null ? 4.0 : 8.0;
        var track = TrackRect(trackHeight);
        if (track.Width <= 0)
        {
            return;
        }

        var t = Maximum > Minimum ? (_value - Minimum) / (Maximum - Minimum) : 0;
        var x = track.X + t * track.Width;
        var r = trackHeight / 2;

        if (gradient is not null)
        {
            context.DrawRectangle(gradient, null, track, r, r);
        }
        else
        {
            context.DrawRectangle(new SolidColorBrush(_track), null, track, r, r);
            var fill = new Rect(track.X, track.Y, Math.Max(trackHeight, x - track.X), trackHeight);
            context.DrawRectangle(new SolidColorBrush(_accent), null, fill, r, r);
        }

        var center = new Point(x, Bounds.Height / 2);
        var thumbColor = ThumbColor?.Invoke(_value) ?? _accent;
        context.DrawEllipse(null, ThumbShadow, center, ThumbRadius + 1.5, ThumbRadius + 1.5);
        context.DrawEllipse(new SolidColorBrush(thumbColor), ThumbRing, center, ThumbRadius, ThumbRadius);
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
        var track = TrackRect(4);
        if (track.Width <= 0)
        {
            return;
        }

        var t = Math.Clamp((p.X - track.X) / track.Width, 0, 1);
        var newValue = Math.Round(Minimum + t * (Maximum - Minimum));
        if (newValue == _value)
        {
            return;
        }

        _value = newValue;
        InvalidateVisual();
        Changed?.Invoke();
    }

    /// <summary>Track inset so the thumb is never clipped at the ends.</summary>
    private Rect TrackRect(double height)
    {
        const double inset = ThumbRadius + 2;
        return new Rect(inset, (Bounds.Height - height) / 2, Math.Max(0, Bounds.Width - inset * 2), height);
    }
}
