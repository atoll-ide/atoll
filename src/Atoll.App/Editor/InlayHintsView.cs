using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Atoll.Core.Editing;
using LogicalDirection = AvaloniaEdit.Document.LogicalDirection;

namespace Atoll.App.Editor;

/// <summary>A hint as it is drawn; <paramref name="Before"/> and <paramref name="After"/>: a gap to the code on that side.</summary>
public sealed record ShownHint(string Label, bool Before, bool After);

/// <summary>The hints of one file in one half of the editor; they follow the edits until the server gives others.</summary>
public sealed class InlayHintStore
{
    private readonly TextMarks<ShownHint> _marks = new();

    public InlayHintStore(TextDocument document) =>
        document.Changed += (_, e) => _marks.Edit(e.Offset, e.RemovalLength, e.InsertionLength, joins: false);

    public TextMarks<ShownHint> Marks => _marks;

    /// <summary>The lines asked about last, and the version of the text then.</summary>
    public (int First, int Last, int Version) Asked { get; set; } = (0, -1, -1);
}

/// <summary>
/// Draws names of parameters and types inside the lines of code. They are not a part of the text: nothing of them is
/// saved, copied or searched, and the caret passes a hint in one step.
/// </summary>
/// <remarks>
/// A hint is an element of a line without a length in the document, so both its sides are the same place in the text.
/// With a caret stop on each, Right would seem to do nothing once and Delete would delete nothing. The stop is the left
/// side: the character after a hint is put into an element that has none at its start (<see cref="AfterHint"/>), and a
/// click to the right of a hint is moved over.
/// </remarks>
public sealed class InlayHintsView
{
    private readonly TextEditor _editor;
    private readonly TextView _view;
    private InlayHintStore? _store;
    private bool _moving;

    public InlayHintsView(TextEditor editor)
    {
        _editor = editor;
        _view = editor.TextArea.TextView;
        _view.ElementGenerators.Add(new HintGenerator(this));
        _view.ElementGenerators.Add(new AfterHintGenerator(this));
        editor.TextArea.Caret.PositionChanged += (_, _) => KeepLeftOfHint();
    }

    public IBrush? Foreground { get; set; }

    public IBrush? Background { get; set; }

    /// <summary>The hints of another file, or none.</summary>
    public void Show(InlayHintStore? store)
    {
        if (!ReferenceEquals(store, _store))
        {
            var drawn = _store?.Marks.Count > 0 || store?.Marks.Count > 0;
            _store = store;
            if (drawn)
            {
                _view.Redraw();
            }
        }
    }

    public void Replace(InlayHintStore store, List<(int, int, ShownHint)> hints)
    {
        if (store.Marks.Replace(hints) && ReferenceEquals(store, _store))
        {
            _view.Redraw();
        }
    }

    private int NextHint(int offset)
    {
        if (_store is not { Marks: { Count: > 0 } marks })
        {
            return -1;
        }

        // IndexFrom passes over marks that end at the offset, and one without a length ends where it starts.
        var index = marks.IndexFrom(Math.Max(0, offset - 1));
        while (index < marks.Count && marks[index].Start < offset)
        {
            index++;
        }

        return index < marks.Count ? index : -1;
    }

    private void KeepLeftOfHint()
    {
        if (_moving || _store is not { Marks.Count: > 0 } || !_view.VisualLinesValid)
        {
            return;
        }

        var caret = _editor.TextArea.Caret;
        if (_view.GetVisualLine(caret.Line) is not { } line)
        {
            return;
        }

        foreach (var element in line.Elements)
        {
            if (element is HintElement && caret.VisualColumn == element.VisualColumn + element.VisualLength)
            {
                _moving = true;
                try
                {
                    caret.Position = new TextViewPosition(caret.Line, caret.Column, element.VisualColumn);
                }
                finally
                {
                    _moving = false;
                }

                return;
            }
        }
    }

    private sealed class HintGenerator(InlayHintsView owner) : VisualLineElementGenerator
    {
        public override int GetFirstInterestedOffset(int startOffset)
        {
            var index = owner.NextHint(startOffset);
            return index >= 0 && owner._store!.Marks[index].Start <= CurrentContext.VisualLine.LastDocumentLine.EndOffset
                ? owner._store.Marks[index].Start : -1;
        }

        public override VisualLineElement? ConstructElement(int offset)
        {
            var index = owner.NextHint(offset);
            return index >= 0 && owner._store!.Marks[index].Start == offset ? new HintElement(owner, owner._store.Marks[index].Value) : null;
        }
    }

    /// <summary>After <see cref="HintGenerator"/> in the list, so it adds the next element at the same place.</summary>
    private sealed class AfterHintGenerator(InlayHintsView owner) : VisualLineElementGenerator
    {
        public override int GetFirstInterestedOffset(int startOffset)
        {
            var end = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
            for (var index = owner.NextHint(startOffset); index >= 0 && index < owner._store!.Marks.Count; index++)
            {
                var start = owner._store.Marks[index].Start;
                if (start >= end)
                {
                    break;
                }

                if (IsPlain(CurrentContext.Document.GetCharAt(start)))
                {
                    return start;
                }
            }

            return -1;
        }

        public override VisualLineElement ConstructElement(int offset) => new AfterHint(CurrentContext.VisualLine);

        // Tabs, the marks of spaces and pairs of surrogates belong to other elements.
        private static bool IsPlain(char c) => !char.IsWhiteSpace(c) && !char.IsControl(c) && !char.IsSurrogate(c);
    }

    /// <summary>One character of code right after a hint; its start is not a stop of the caret, see the remarks above.</summary>
    private sealed class AfterHint(VisualLine line) : VisualLineText(line, 1)
    {
        public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode)
        {
            var position = base.GetNextCaretPosition(visualColumn, direction, mode);
            if (position != VisualColumn)
            {
                return position;
            }

            return direction == LogicalDirection.Forward ? base.GetNextCaretPosition(VisualColumn, direction, mode) : -1;
        }
    }

    private sealed class HintElement(InlayHintsView owner, ShownHint hint) : VisualLineElement(1, 0)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) =>
            new HintRun(hint, context.GlobalTextRunProperties, owner.Foreground ?? Brushes.Gray, owner.Background);

        public override int GetVisualColumn(int relativeTextOffset) => VisualColumn;

        public override int GetRelativeOffset(int visualColumn) => RelativeTextOffset;

        public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode)
        {
            // The text before it ends with a stop; at the start of a line there is none.
            if (RelativeTextOffset > 0)
            {
                return -1;
            }

            return direction == LogicalDirection.Forward ? visualColumn < VisualColumn ? VisualColumn : -1
                : visualColumn > VisualColumn ? VisualColumn : -1;
        }
    }

    private sealed class HintRun : DrawableTextRun
    {
        private const double Padding = 4;
        private const double Gap = 5;

        private readonly FormattedText _text;
        private readonly IBrush? _background;
        private readonly double _left;

        public HintRun(ShownHint hint, TextRunProperties code, IBrush foreground, IBrush? background)
        {
            Properties = code;
            _background = background;
            _text = new FormattedText(hint.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, code.Typeface,
                Math.Max(8, code.FontRenderingEmSize * 0.85), foreground);
            _left = hint.Before ? Gap : 1;
            Size = new Size(_left + _text.WidthIncludingTrailingWhitespace + 2 * Padding + (hint.After ? Gap : 1), _text.Height);
        }

        public override TextRunProperties Properties { get; }

        public override Size Size { get; }

        public override double Baseline => _text.Baseline;

        public override void Draw(DrawingContext drawingContext, Point origin)
        {
            var width = _text.WidthIncludingTrailingWhitespace + 2 * Padding;
            if (_background is not null)
            {
                drawingContext.DrawRectangle(_background, null, new RoundedRect(new Rect(origin.X + _left, origin.Y, width, Size.Height), 3));
            }

            drawingContext.DrawText(_text, new Point(origin.X + _left + Padding, origin.Y));
        }
    }

    /// <summary>For tests: labels in the drawn line.</summary>
    internal IEnumerable<string> LabelsForTests => _store is null ? [] : Enumerable.Range(0, _store.Marks.Count).Select(i => _store.Marks[i].Value.Label);
}
