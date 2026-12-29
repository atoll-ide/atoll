using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using Atoll.App.Editor;
using Atoll.App.UI;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// The code editors on screen (<see cref="EditorView"/>). Everything in the window that works with "the
/// editor" — commands, find, navigation, the gutter — works with the active one through the properties
/// below; what belongs to one editor (its controllers, margins, event handlers) is made and wired here.
/// </summary>
public partial class MainWindow
{
    /// <summary>The editor of the focused half.</summary>
    private EditorView _view => _group.View;

    private TextEditor Editor => _view.Editor;
    private Canvas EditorOverlay => _view.Overlay;
    private SyntaxHighlighter _highlighter => _view.Highlighter;
    private CodeCompletionController _codeCompletion => _view.Completion;
    private DiagnosticsView _diagnosticsView => _view.Diagnostics;
    private TypingAssist _typingAssist => _view.Typing;
    private HoverController _hoverController => _view.Hover;
    private SignatureHelpController _signatureController => _view.Signature;
    private MultiCursorController _multiCursor => _view.MultiCursor;
    private SearchHighlightRenderer _findRenderer => _view.FindRenderer;
    private SearchHighlightRenderer _symbolHighlights => _view.SymbolHighlights;
    private Border _bulb => _view.Bulb;

    /// <summary>
    /// A view for an editor control: its own highlighting and controllers. The order matters for keys:
    /// completion first (Enter/Tab in the list), then the typing help, then several carets.
    /// </summary>
    private EditorView CreateEditorView(TextEditor editor, Canvas overlay)
    {
        var view = new EditorView(editor, overlay);
        if (editor.Parent is Panel panel && System.Linq.Enumerable.FirstOrDefault(System.Linq.Enumerable.OfType<Minimap>(panel.Children)) is { } minimap)
        {
            view.Minimap = minimap;
            minimap.Attach(editor);
        }

        view.Highlighter = new SyntaxHighlighter(editor);
        view.Highlighter.ThemeApplied += ApplyEditorBrushes;
        if (view.Minimap is { } colored)
        {
            colored.LineColors = view.Highlighter.LineColors;
            view.Highlighter.ThemeApplied += colored.InvalidateVisual;
        }
        view.Highlighter.Error += ex => StatusText.Text = L.T("status.highlightError", "Highlighting error: {0}", ex.Message);

        view.InlayHints = new InlayHintsView(editor);
        view.Completion = new CodeCompletionController(editor, CodeCompletionPopup, CodeCompletionList, _editorService,
            view.Highlighter.ScopesAt, new CompletionDocsView(CodeCompletionDocs, CodeCompletionDocsContent));
        view.Completion.Error += ex => StatusText.Text = L.T("status.completionError", "Completion error: {0}", ex.Message);
        view.Typing = new TypingAssist(editor, TypingContextAt, () => view.Completion.IsOpen);
        view.Diagnostics = new DiagnosticsView(editor, DiagnosticsText, ShowProblemText);

        view.MultiCursor = new MultiCursorController(editor, NewlineOfActive, text => StatusText.Text = text);
        view.MultiCursor.Activated += () =>
        {
            // Completion, hints and the light bulb work with one caret.
            view.Completion.Reset();
            HideCodePopups();
        };

        view.Hover = new HoverController(editor, HoverPopup, HoverBorder, HoverContent, _editorService, () => _active?.EditorDocument);
        view.Signature = new SignatureHelpController(editor, SignaturePopup, SignatureContent, _editorService, () => _active?.EditorDocument);
        return view;
    }

    /// <summary>One line in the status bar for the problem at the caret (the full text is in the hover).</summary>
    private void ShowProblemText(string? message)
    {
        // Compiler messages may carry the code line and a "^" marker below (shader server), which made
        // the bar several lines tall.
        var firstLine = message?.Split('\n')[0].TrimEnd('\r') ?? "";
        ProblemText.Text = message is not null && message.Contains('\n') ? firstLine + " …" : firstLine;
        ProblemText.IsVisible = message is not null;
        StatusText.IsVisible = message is null;
    }

    /// <summary>
    /// The window's handlers on one editor: caret, text changes, scrolling, wheel, Ctrl+click, the light bulb.
    /// What works with "the" editor only reacts while its half is the focused one.
    /// </summary>
    private void WireEditorView(EditorGroup group)
    {
        var view = group.View;
        bool Focused() => ReferenceEquals(group, _group);
        var editor = view.Editor;
        var area = editor.TextArea;
        var textView = area.TextView;

        // Editor settings: Ctrl+wheel, auto-save.
        editor.AddHandler(PointerWheelChangedEvent, OnEditorWheel, RoutingStrategies.Tunnel);
        editor.TextChanged += (_, _) => ScheduleAutoSave();

        // Very long lines (minified files): only their start is laid out. First, before the colorizers split the line.
        textView.LineTransformers.Insert(0, view.LongLines);

        // Find in the file.
        textView.BackgroundRenderers.Add(view.FindRenderer);
        editor.TextChanged += (_, _) =>
        {
            if (FindBar.IsVisible && Focused()) ScheduleFind(moveToNearest: false);
        };

        // Tunnel: Ctrl+click must reach us before the editor turns it into a selection.
        area.AddHandler(PointerPressedEvent, OnEditorPointerPressed, RoutingStrategies.Tunnel);

        // Panes (Markdown preview) follow the scrolling. Later, not inside the event: it is also raised
        // in the middle of a document change (see PostOnce).
        var report = new PostOnce(() =>
        {
            if (Focused()) ReportEditorScroll();
        });
        textView.ScrollOffsetChanged += (_, _) => report.Request();

        // Language features: symbol highlights, breadcrumbs, quick fixes.
        textView.BackgroundRenderers.Add(view.SymbolHighlights);
        area.Caret.PositionChanged += (_, _) =>
        {
            if (!Focused())
            {
                return;
            }

            if (_codeActions is { } found && found.Offset != editor.CaretOffset)
            {
                HideBulb();
            }

            _caretIdle.Stop();
            _caretIdle.Start();
            UpdateBreadcrumbs();
        };
        editor.TextChanged += (_, _) =>
        {
            if (!Focused())
            {
                return;
            }

            ClearSymbolHighlights();
            HideBulb();
            _documentIdle.Stop();
            _documentIdle.Start();
            _semanticIdle.Stop();
            _semanticIdle.Start();
        };
        // Not right away: AvaloniaEdit also raises ScrollOffsetChanged in the middle of a document change,
        // when the old line layout is gone and the new one does not exist yet. Asking the view for line
        // positions there threw, left the editor without a layout, and the next mouse move crashed the IDE.
        var positionBulb = new PostOnce(() =>
        {
            if (Focused()) PositionBulb();
        });
        textView.ScrollOffsetChanged += (_, _) =>
        {
            positionBulb.Request();
            if (Focused() && HintsOn)
            {
                _hintScroll.Stop();
                _hintScroll.Start();
            }
        };
        editor.PointerEntered += (_, _) => { if (view.FoldingMargin is not null) view.FoldingMargin.ShowOpen = true; };
        editor.PointerExited += (_, _) => { if (view.FoldingMargin is not null) view.FoldingMargin.ShowOpen = false; };

        view.Bulb = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(4),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            IsVisible = false,
            Child = Atoll.Sdk.UI.Icons.View(Atoll.Sdk.UI.Icons.Lightbulb, 14, new SolidColorBrush(Color.Parse("#D7A21E"))),
        };
        ToolTip.SetTip(view.Bulb, L.T("editor.quickFixes", "Quick Fixes (Ctrl+.)"));
        view.Bulb.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            _ = ShowCodeActionsAsync();
        };
        view.Overlay.Children.Add(view.Bulb);

        // The caret position in the status bar; the margins in the theme's colors.
        area.Caret.PositionChanged += (_, _) =>
        {
            if (Focused()) UpdateCaretText();
        };
        InGroup(group, StyleEditorMargins);
        area.LeftMargins.CollectionChanged += (_, _) => InGroup(group, StyleEditorMargins);
    }
}
