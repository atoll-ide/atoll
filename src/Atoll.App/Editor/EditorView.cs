using System;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Folding;

namespace Atoll.App.Editor;

/// <summary>
/// One code editor on screen with everything that belongs to it: highlighting (TextMate is installed per
/// editor), completion, typing help, hover and parameter hints, several carets, folding, the gutter parts,
/// the find and symbol highlights and the light bulb over the code. The window has one per half of the
/// editor area; the popups (completion list, hover) are shared, only the focused editor uses them.
/// </summary>
public sealed class EditorView
{
    public EditorView(TextEditor editor, Canvas overlay)
    {
        Editor = editor;
        Overlay = overlay;
        RedrawText = () => editor.TextArea.TextView.Redraw();
    }

    /// <summary>Redraws this editor's text (line backgrounds from plugins changed).</summary>
    public Action RedrawText { get; }

    public TextEditor Editor { get; }

    /// <summary>Over the code: the light bulb of quick fixes.</summary>
    public Canvas Overlay { get; }

    /// <summary>The file tab this editor shows, or null.</summary>
    public EditorTab? Tab { get; set; }

    public SyntaxHighlighter Highlighter { get; set; } = null!;
    public CodeCompletionController Completion { get; set; } = null!;
    public TypingAssist Typing { get; set; } = null!;
    public DiagnosticsView Diagnostics { get; set; } = null!;
    public InlayHintsView InlayHints { get; set; } = null!;
    public HoverController Hover { get; set; } = null!;
    public SignatureHelpController Signature { get; set; } = null!;
    public MultiCursorController MultiCursor { get; set; } = null!;

    public SearchHighlightRenderer FindRenderer { get; } = new();

    /// <summary>Other places of the symbol at the caret.</summary>
    public SearchHighlightRenderer SymbolHighlights { get; } = new()
    {
        MatchBrush = new SolidColorBrush(Color.FromArgb(0x38, 0x9A, 0xA4, 0xB8)),
    };

    /// <summary>Draws only the start of very long lines.</summary>
    public LongLineTransformer LongLines { get; } = new();

    public Border Bulb { get; set; } = null!;

    /// <summary>The picture of the file to the right of the code (null if the editor has none).</summary>
    public Minimap? Minimap { get; set; }

    public FoldingManager? Folding { get; set; }
    public EditorTab? FoldingTab { get; set; }
    public ChevronFoldingMargin? FoldingMargin { get; set; }

    public LineChangeMargin? ChangeMargin { get; set; }
    public AnnotationMargin? AnnotationMargin { get; set; }
    public LineHighlightRenderer? LineHighlights { get; set; }
    public LineActionsLayer? LineActions { get; set; }
    public BreakpointMargin? BreakpointMargin { get; set; }
    public ExecutionLineRenderer? ExecutionLine { get; set; }
}
