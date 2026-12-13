using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Atoll.Core.Debugging;

namespace Atoll.App.Editor;

/// <summary>
/// The breakpoint column before the line numbers, as in VS Code: a click sets or removes a breakpoint,
/// a faint dot shows where a click would put one, and the yellow arrow marks the line the program stopped on.
/// No width when the file's language has no debugger (nothing about debugging is shown then).
/// </summary>
public sealed class BreakpointMargin : AbstractMargin
{
    private const double MarginWidth = 18;
    private const double Radius = 4.5;

    private BreakpointStore? _store;
    private string? _path;
    private int? _hoverLine;
    private bool _active;
    private int? _executionLine;

    public IBrush BreakpointBrush { get; set; } = new SolidColorBrush(Color.Parse("#E5534B"));
    public IBrush DisabledBrush { get; set; } = new SolidColorBrush(Color.Parse("#6E7281"));
    public IBrush HoverBrush { get; set; } = new SolidColorBrush(Color.FromArgb(0x59, 0xE5, 0x53, 0x4B));
    public IBrush GlyphBrush { get; set; } = Brushes.White;

    /// <summary>The theme's accent: where the program stopped.</summary>
    private IBrush Accent => this.TryFindResource("Ide.Accent", ActualThemeVariant, out var r) && r is IBrush b ? b : Brushes.CornflowerBlue;

    /// <summary>A breakpoint was set or removed by a click: the window says so in the status bar.</summary>
    public event Action<int, bool>? Toggled;

    /// <summary>Right click on a line: the window shows the breakpoint's menu.</summary>
    public event Action<int, Point>? MenuRequested;

    /// <summary>Shows the breakpoints of <paramref name="path"/>; <paramref name="active"/>: its language can be debugged.</summary>
    public void Show(BreakpointStore store, string? path, bool active)
    {
        _store = store;
        _path = path;
        _hoverLine = null;
        if (_active != active)
        {
            _active = active;
            InvalidateMeasure();
        }

        InvalidateVisual();
    }

    /// <summary>The 1-based line the program stopped on in this file, or null.</summary>
    public int? ExecutionLine
    {
        get => _executionLine;
        set
        {
            if (_executionLine != value)
            {
                _executionLine = value;
                InvalidateVisual();
            }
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

    protected override Size MeasureOverride(Size availableSize) => new(_active ? MarginWidth : 0, 0);

    public override void Render(DrawingContext context)
    {
        // Transparent background: the margin takes clicks and hover on its whole height.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (!_active || TextView is not { VisualLinesValid: true } textView || _store is null || _path is null)
        {
            return;
        }

        var scroll = textView.ScrollOffset.Y;
        foreach (var visualLine in textView.VisualLines)
        {
            var line = visualLine.FirstDocumentLine.LineNumber;
            var middle = visualLine.VisualTop - scroll + visualLine.Height / 2;
            var center = new Point(MarginWidth / 2 + 1, middle);
            if (_store.At(_path, line) is { } breakpoint)
            {
                DrawBreakpoint(context, center, breakpoint);
                if (line == _executionLine)
                {
                    // Stopped on a breakpoint: an accent ring around the dot instead of the pointer over it.
                    context.DrawEllipse(null, new Pen(Accent, 1.6), center, Radius + 2.6, Radius + 2.6);
                    continue;
                }
            }
            else if (line == _hoverLine)
            {
                context.DrawEllipse(HoverBrush, null, center, Radius, Radius);
            }

            if (line == _executionLine)
            {
                DrawArrow(context, middle);
            }
        }
    }

    private void DrawBreakpoint(DrawingContext context, Point center, Breakpoint breakpoint)
    {
        var fill = breakpoint.Enabled ? BreakpointBrush : DisabledBrush;
        if (breakpoint.State == BreakpointState.Unverified)
        {
            // Set, but the debugger could not bind it (no code there, a module not loaded): a ring.
            context.DrawEllipse(null, new Pen(fill, 1.5), center, Radius - 0.5, Radius - 0.5);
            return;
        }

        if (breakpoint.IsLogpoint)
        {
            // A logpoint prints instead of stopping: a diamond, as in VS Code.
            var diamond = new StreamGeometry();
            using (var g = diamond.Open())
            {
                g.BeginFigure(new Point(center.X, center.Y - Radius - 0.5), true);
                g.LineTo(new Point(center.X + Radius + 0.5, center.Y));
                g.LineTo(new Point(center.X, center.Y + Radius + 0.5));
                g.LineTo(new Point(center.X - Radius - 0.5, center.Y));
                g.EndFigure(true);
            }

            context.DrawGeometry(fill, null, diamond);
            return;
        }

        context.DrawEllipse(fill, null, center, Radius, Radius);
        if (breakpoint.HasCondition)
        {
            // A condition: a light core in the dot (it stops only sometimes); the condition is in the panel and the menu.
            context.DrawEllipse(GlyphBrush, null, center, 1.6, 1.6);
        }
    }

    /// <summary>
    /// Where the program stopped: a small pointer in the theme's accent, the colour of the line's band (on a
    /// breakpoint's line the dot gets an accent ring instead, see <see cref="Render"/>).
    /// </summary>
    private void DrawArrow(DrawingContext context, double middle)
    {
        var x = MarginWidth / 2 + 1;
        var pointer = new StreamGeometry();
        using (var g = pointer.Open())
        {
            g.BeginFigure(new Point(x - 4, middle - 5), true);
            g.LineTo(new Point(x + 5, middle));
            g.LineTo(new Point(x - 4, middle + 5));
            g.EndFigure(true);
        }

        context.DrawGeometry(Accent, null, pointer);
    }

    private int? LineAt(Point position)
    {
        if (TextView is not { VisualLinesValid: true } textView || textView.Document is null)
        {
            return null;
        }

        var visualLine = textView.GetVisualLineFromVisualTop(position.Y + textView.ScrollOffset.Y);
        return visualLine?.FirstDocumentLine.LineNumber;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var line = _active ? LineAt(e.GetPosition(this)) : null;
        if (line != _hoverLine)
        {
            _hoverLine = line;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoverLine is not null)
        {
            _hoverLine = null;
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!_active || _store is null || _path is null || LineAt(e.GetPosition(this)) is not { } line)
        {
            return;
        }

        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsRightButtonPressed)
        {
            MenuRequested?.Invoke(line, e.GetPosition(this));
        }
        else if (point.Properties.IsLeftButtonPressed)
        {
            Toggled?.Invoke(line, _store.Toggle(_path, line));
        }

        e.Handled = true; // no selection of the line, as a click on the numbers would do
    }
}

/// <summary>The line the program stopped on: a yellow band across the text.</summary>
public sealed class ExecutionLineRenderer : IBackgroundRenderer
{
    /// <summary>The 1-based line, or null.</summary>
    public int? Line { get; set; }

    /// <summary>True for the top frame (where the program is), false for a frame picked lower in the call stack.</summary>
    public bool IsTopFrame { get; set; } = true;

    /// <summary>How strongly the theme's accent tints the line: where the program is, and a frame picked lower in the stack.</summary>
    private const byte TopAlpha = 0x38;
    private const byte FrameAlpha = 0x18;

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Line is not { } line || !textView.VisualLinesValid || textView.Document is null || line < 1 || line > textView.Document.LineCount)
        {
            return;
        }

        // Only when the line is on screen (a folded or scrolled-away line has no visual line).
        if (textView.GetVisualLine(line) is not { } visualLine)
        {
            return;
        }

        var accent = textView.TryFindResource("Ide.Accent", textView.ActualThemeVariant, out var r) && r is ISolidColorBrush b ? b.Color : Colors.CornflowerBlue;
        var top = visualLine.VisualTop - textView.ScrollOffset.Y;
        var width = textView.Bounds.Width + textView.ScrollOffset.X;
        drawingContext.FillRectangle(new SolidColorBrush(Color.FromArgb(IsTopFrame ? TopAlpha : FrameAlpha, accent.R, accent.G, accent.B)), new Rect(0, top, width, visualLine.Height));
        if (!IsTopFrame)
        {
            // A frame up the stack: only an outline, so it does not look like where the program is.
            drawingContext.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x66, accent.R, accent.G, accent.B)), 1),
                new Rect(0.5, top + 0.5, width - 1, visualLine.Height - 1));
        }
    }
}
