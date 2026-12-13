using System.Linq;
using Avalonia.Media;
using Atoll.App.Editor;

namespace Atoll.App;

/// <summary>Gutter parts from plugins: line change marks next to the numbers and the annotation (blame) column.</summary>
public partial class MainWindow
{
    private LineChangeMargin? _changeMargin { get => _view.ChangeMargin; set => _view.ChangeMargin = value; }
    private AnnotationMargin? _annotationMargin { get => _view.AnnotationMargin; set => _view.AnnotationMargin = value; }
    private LineHighlightRenderer? _lineHighlights { get => _view.LineHighlights; set => _view.LineHighlights = value; }
    private LineActionsLayer? _lineActions { get => _view.LineActions; set => _view.LineActions = value; }

    /// <summary>
    /// Both margins are added once and stay, like the folding gutter: the annotation column before the line
    /// numbers (no width without annotations), the change strip right after them.
    /// </summary>
    private void EnsureGutterMargins()
    {
        var margins = Editor.TextArea.LeftMargins;
        if (_annotationMargin is null)
        {
            _annotationMargin = new AnnotationMargin();
            margins.Insert(0, _annotationMargin);
        }

        if (_changeMargin is null)
        {
            _changeMargin = new LineChangeMargin();
            var numbers = margins.OfType<AvaloniaEdit.Editing.LineNumberMargin>().FirstOrDefault();
            margins.Insert(numbers is null ? margins.Count : margins.IndexOf(numbers) + 1, _changeMargin);
        }

        // Breakpoints: right before the line numbers (no width unless the language can be debugged).
        if (_view.BreakpointMargin is null)
        {
            var breakpoints = new BreakpointMargin();
            breakpoints.Toggled += OnBreakpointClicked;
            breakpoints.MenuRequested += (line, point) => ShowBreakpointMenu(breakpoints, line, point);
            var numbers = margins.OfType<AvaloniaEdit.Editing.LineNumberMargin>().FirstOrDefault();
            margins.Insert(numbers is null ? margins.Count : margins.IndexOf(numbers), breakpoints);
            _view.BreakpointMargin = breakpoints;
        }

        // Line backgrounds and buttons from plugins (merge conflicts) live in the text view itself.
        var textView = Editor.TextArea.TextView;
        if (_lineHighlights is null)
        {
            _lineHighlights = new LineHighlightRenderer();
            textView.BackgroundRenderers.Add(_lineHighlights);
        }

        if (_view.ExecutionLine is null)
        {
            _view.ExecutionLine = new ExecutionLineRenderer();
            textView.BackgroundRenderers.Add(_view.ExecutionLine);
        }

        if (_lineActions is null)
        {
            _lineActions = new LineActionsLayer(textView);
            textView.InsertLayer(_lineActions, AvaloniaEdit.Rendering.KnownLayer.Text, AvaloniaEdit.Rendering.LayerInsertionPosition.Above);

            // Text view layers are visual children only; without a logical parent the buttons get no
            // styles or templates and stay empty.
            ((Avalonia.Controls.ISetLogicalParent)_lineActions).SetParent(textView);
        }

        StyleGutterMargins();
    }

    /// <summary>A tab became active: its marks and annotations.</summary>
    private void ShowGutterOf(EditorTab? tab)
    {
        EnsureGutterMargins();
        var document = tab is { Kind: TabKind.File, IsLarge: false } ? tab.EditorDocument : null;
        _changeMargin!.Source = document;
        _annotationMargin!.Source = document;
        if (_lineHighlights!.Source is { } old)
        {
            old.DecorationsChanged -= _view.RedrawText;
        }

        _lineHighlights.Source = document;
        if (document is not null)
        {
            document.DecorationsChanged += _view.RedrawText;
        }

        _lineActions!.Source = document;
        ShowBreakpointsOf(_view, document?.FilePath);
        Editor.TextArea.TextView.Redraw();
    }

    private void StyleGutterMargins()
    {
        if (_palette is not { } p)
        {
            return;
        }

        if (_changeMargin is { } changes)
        {
            changes.ModifiedBrush = new SolidColorBrush(p.Accent);
            changes.AddedBrush = new SolidColorBrush(Color.Parse(p.IsDark ? "#73C991" : "#2E8B57"));
            changes.DeletedBrush = new SolidColorBrush(Color.Parse(p.IsDark ? "#F48771" : "#C72E2E"));
            changes.InvalidateVisual();
        }

        if (_annotationMargin is { } annotations)
        {
            annotations.TextBrush = new SolidColorBrush(p.TextMuted);
            annotations.HoverTextBrush = new SolidColorBrush(p.Text);
            annotations.StripeColor = p.Accent;
            annotations.InvalidateVisual();
        }

        if (_lineHighlights is { } highlights)
        {
            highlights.Ours = p.Accent;
            highlights.Theirs = Color.Parse(p.IsDark ? "#73C991" : "#2E8B57");
            highlights.Base = p.TextMuted;
            Editor.TextArea.TextView.Redraw();
        }

        if (_lineActions is { } actions)
        {
            actions.ButtonBackground = new SolidColorBrush(p.Surface2);
        }
    }
}
