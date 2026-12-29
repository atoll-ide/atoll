using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Atoll.Sdk;

namespace Atoll.App.Editor;

/// <summary>
/// Shows the diagnostics of the active file: wavy underlines, the message under the caret in the
/// status bar, and the counts (✖ errors, ⚠ warnings). On hover they appear in the hover island
/// (<see cref="HoverController"/>).
/// </summary>
public sealed class DiagnosticsView : IBackgroundRenderer
{
    private static readonly IPen ErrorPen = new Pen(new SolidColorBrush(Color.Parse("#F14C4C")), 1.1);
    private static readonly IPen WarningPen = new Pen(new SolidColorBrush(Color.Parse("#D7A21E")), 1.1);
    private static readonly IPen InfoPen = new Pen(new SolidColorBrush(Color.Parse("#3794FF")), 1.1);
    private static readonly IPen HintPen = new Pen(new SolidColorBrush(Color.Parse("#8A8F98")), 1, new DashStyle(new double[] { 1, 2 }, 0));

    private readonly TextEditor _editor;
    private readonly TextBlock _countsText;
    private readonly Action<string?> _showCaretMessage;
    private EditorDocument? _document;

    /// <param name="showCaretMessage">Shows the message under the caret (null: nothing there).</param>
    public DiagnosticsView(TextEditor editor, TextBlock countsText, Action<string?> showCaretMessage)
    {
        _editor = editor;
        _countsText = countsText;
        _showCaretMessage = showCaretMessage;

        var textView = editor.TextArea.TextView;
        textView.BackgroundRenderers.Add(this);
        editor.TextArea.Caret.PositionChanged += (_, _) => UpdateCaretMessage();
    }

    public KnownLayer Layer => KnownLayer.Selection;

    /// <summary>Follow another document (the active tab changed); null for tabs without one.</summary>
    public void Show(EditorDocument? document)
    {
        if (_document is not null)
        {
            _document.DiagnosticsChanged -= Refresh;
        }

        _document = document;
        if (document is not null)
        {
            document.DiagnosticsChanged += Refresh;
        }

        Refresh();
    }

    private void Refresh()
    {
        var diagnostics = _document?.Diagnostics;
        var errors = diagnostics?.Count(d => d.Severity == DiagnosticSeverity.Error) ?? 0;
        var warnings = diagnostics?.Count(d => d.Severity == DiagnosticSeverity.Warning) ?? 0;
        ShowCounts(errors, warnings);
        _editor.TextArea.TextView.InvalidateLayer(Layer);
        UpdateCaretMessage();
    }

    private static readonly IBrush ErrorBrush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#F14C4C"));
    private static readonly IBrush WarningBrush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#D7A21E"));

    /// <summary>Errors and warnings in the status bar: drawn icons with their numbers, nothing when there are none.</summary>
    private void ShowCounts(int errors, int warnings)
    {
        var inlines = _countsText.Inlines ??= new InlineCollection();
        inlines.Clear();
        if (errors + warnings == 0)
        {
            return;
        }

        static InlineUIContainer Icon(string data, IBrush brush) =>
            new(Atoll.Sdk.UI.Icons.View(data, 12, brush)) { BaselineAlignment = BaselineAlignment.Center };

        inlines.Add(Icon(Atoll.Sdk.UI.Icons.Error, ErrorBrush));
        inlines.Add(new Run($" {errors}   "));
        inlines.Add(Icon(Atoll.Sdk.UI.Icons.Warning, WarningBrush));
        inlines.Add(new Run($" {warnings}"));
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_document is not { } document || document.Diagnostics.Count == 0 || !textView.VisualLinesValid
            || textView.VisualLines.Count == 0 || !ReferenceEquals(textView.Document, _editor.Document))
        {
            return;
        }

        var first = textView.VisualLines[0].FirstDocumentLine.Offset;
        var last = textView.VisualLines[^1].LastDocumentLine.EndOffset;
        foreach (var segment in document.Diagnostics.FindOverlappingSegments(first, last - first)
                     .OrderByDescending(s => s.Severity)) // errors drawn last, on top
        {
            if (segment.Severity == DiagnosticSeverity.Hint && (segment.IsUnnecessary || segment.IsDeprecated))
            {
                continue; // the text itself shows it (SemanticColorizer)
            }

            var pen = segment.Severity switch
            {
                DiagnosticSeverity.Error => ErrorPen,
                DiagnosticSeverity.Warning => WarningPen,
                DiagnosticSeverity.Information => InfoPen,
                _ => HintPen,
            };

            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment, false))
            {
                DrawWave(drawingContext, pen, rect, segment.Severity == DiagnosticSeverity.Hint);
            }
        }
    }

    private static void DrawWave(DrawingContext context, IPen pen, Rect rect, bool straight)
    {
        var y = rect.Bottom - 1.5;
        if (straight)
        {
            context.DrawLine(pen, new Point(rect.Left, y), new Point(rect.Right, y));
            return;
        }

        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            const double step = 2.5;
            g.BeginFigure(new Point(rect.Left, y), false);
            var up = true;
            for (var x = rect.Left + step; x <= rect.Right + step; x += step)
            {
                g.LineTo(new Point(Math.Min(x, rect.Right), up ? y - 1.5 : y));
                up = !up;
            }

            g.EndFigure(false);
        }

        context.DrawGeometry(null, pen, geometry);
    }

    // ---------- Messages ----------

    private void UpdateCaretMessage()
    {
        if (_document is not { Diagnostics.Count: > 0 } document)
        {
            _showCaretMessage(null);
            return;
        }

        var caret = _editor.CaretOffset;
        var segment = document.Diagnostics.FindSegmentsContaining(caret)
            .Concat(caret > 0 ? document.Diagnostics.FindSegmentsContaining(caret - 1) : Enumerable.Empty<DiagnosticSegment>())
            .OrderBy(s => s.Severity)
            .FirstOrDefault();
        _showCaretMessage(segment?.Text);
    }
}
