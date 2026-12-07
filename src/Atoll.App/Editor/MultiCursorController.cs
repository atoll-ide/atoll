using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Atoll.Core.Editing;
using Atoll.Core.Localization;

namespace Atoll.App.Editor;

/// <summary>The editor's document as <see cref="ILineText"/> for the multi-cursor logic (no copy of the text).</summary>
internal sealed class DocumentLineText(TextDocument document) : ILineText
{
    public int Length => document.TextLength;
    public int LineCount => document.LineCount;
    public int LineOf(int offset) => document.GetLineByOffset(Math.Clamp(offset, 0, document.TextLength)).LineNumber - 1;
    public int LineStart(int line) => document.GetLineByNumber(line + 1).Offset;
    public int LineLength(int line) => document.GetLineByNumber(line + 1).Length;
    public char CharAt(int offset) => document.GetCharAt(offset);
    public string Text(int offset, int length) => document.GetText(offset, length);
    public int IndexOf(string value, int start, int count) => document.IndexOf(value, start, count, StringComparison.Ordinal);
}

/// <summary>
/// Several carets in the editor. AvaloniaEdit has one caret, so while there are more, this controller
/// owns typing, deleting, moving and the clipboard; the main caret is the editor's own (shown by it),
/// the others are drawn by <see cref="Renderer"/>. Every edit is one undo step. Clicking without Alt,
/// switching files, undo or an edit from elsewhere go back to a single caret.
/// </summary>
public sealed class MultiCursorController
{
    private readonly TextEditor _editor;
    private readonly Func<string> _newline;
    private readonly Action<string> _status;
    private readonly Renderer _renderer;
    private List<CaretRange> _carets = new();
    private bool _syncing;

    /// <summary>Raised when several carets appear (completion and hints step aside).</summary>
    public event Action? Activated;

    public MultiCursorController(TextEditor editor, Func<string> newline, Action<string> status)
    {
        _editor = editor;
        _newline = newline;
        _status = status;
        _renderer = new Renderer(this);
        editor.TextArea.TextView.BackgroundRenderers.Add(_renderer);

        var area = editor.TextArea;
        area.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);
        area.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        area.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        area.Caret.PositionChanged += (_, _) =>
        {
            if (!_syncing && IsActive)
            {
                Clear(); // a plain click or a command moved the caret: back to one
            }
        };
        editor.DocumentChanged += (_, _) => Reset();
        editor.TextChanged += (_, _) =>
        {
            if (!_syncing && IsActive)
            {
                Clear(); // undo, formatting, a plugin's edit
            }
        };
    }

    public bool IsActive => _carets.Count > 1;

    public int Count => Math.Max(1, _carets.Count);

    /// <summary>Back to the editor's single caret (where the main one is).</summary>
    public void Clear()
    {
        if (_carets.Count == 0)
        {
            return;
        }

        _carets.Clear();
        Invalidate();
    }

    /// <summary>A new document in the editor: forget the carets without touching it.</summary>
    private void Reset()
    {
        _carets.Clear();
    }

    private TextDocument Document => _editor.Document;

    private ILineText Text => new DocumentLineText(Document);

    /// <summary>The carets now: ours, or the editor's caret and selection.</summary>
    private List<CaretRange> Current()
    {
        if (IsActive)
        {
            return _carets.ToList();
        }

        var area = _editor.TextArea;
        var caret = area.Caret.Offset;
        if (area.Selection.IsEmpty || area.Selection.SurroundingSegment is not { } segment)
        {
            return new List<CaretRange> { CaretRange.At(caret) };
        }

        var anchor = caret == segment.EndOffset ? segment.Offset : segment.EndOffset;
        return new List<CaretRange> { new(anchor, caret) };
    }

    // ---------- Commands ----------

    public void AddNextOccurrence()
    {
        if (MultiCursor.AddNextOccurrence(Text, Current()) is { } next)
        {
            Set(next);
        }
        else
        {
            _status(L.T("multiCursor.noMore", "No more occurrences"));
        }
    }

    public void SelectAllOccurrences() => Set(MultiCursor.SelectAllOccurrences(Text, Current()));

    public void AddCaretOnLine(bool above) => Set(MultiCursor.AddCaretOnLine(Text, Current(), above));

    private void Set(List<CaretRange> carets)
    {
        var wasActive = IsActive;
        _carets = carets;
        SyncMain();
        Invalidate();
        if (IsActive)
        {
            if (!wasActive)
            {
                Activated?.Invoke();
            }

            _status(L.T("multiCursor.count", "Cursors: {0} · Esc — keep one", _carets.Count));
        }
    }

    /// <summary>The main (last added) caret goes into the editor's caret and selection, scrolled into view.</summary>
    private void SyncMain()
    {
        if (_carets.Count == 0)
        {
            return;
        }

        var main = _carets[^1];
        var area = _editor.TextArea;
        _syncing = true;
        try
        {
            area.Caret.Offset = main.Caret;
            area.Selection = main.IsEmpty ? Selection.Create(area, main.Caret, main.Caret) : Selection.Create(area, main.Start, main.End);
            area.Caret.BringCaretToView();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void Invalidate()
    {
        _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Caret);
    }

    private void Apply(MultiEdit edit)
    {
        var document = Document;
        _syncing = true;
        try
        {
            using (document.RunUpdate())
            {
                foreach (var change in edit.Changes)
                {
                    document.Replace(change.Offset, change.RemovedLength, change.Inserted);
                }
            }
        }
        finally
        {
            _syncing = false;
        }

        _carets = edit.Carets.ToList();
        SyncMain();
        Invalidate();
    }

    // ---------- Input while there are several carets ----------

    private void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (!IsActive || string.IsNullOrEmpty(e.Text) || _editor.IsReadOnly)
        {
            return;
        }

        e.Handled = true;
        Apply(MultiCursor.Insert(_carets, e.Text));
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsActive)
        {
            return;
        }

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var plain = (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None;
        CaretMove? move = e.Key switch
        {
            Key.Left when ctrl => CaretMove.WordLeft,
            Key.Right when ctrl => CaretMove.WordRight,
            Key.Left => CaretMove.Left,
            Key.Right => CaretMove.Right,
            Key.Up when plain => CaretMove.Up,
            Key.Down when plain => CaretMove.Down,
            Key.Home when plain => CaretMove.Home,
            Key.End when plain => CaretMove.End,
            _ => null,
        };

        if (move is { } m && (plain || (ctrl && e.Key is Key.Left or Key.Right)))
        {
            e.Handled = true;
            _carets = MultiCursor.Move(Text, _carets, m, shift);
            SyncMain();
            Invalidate();
            return;
        }

        if (e.KeyModifiers == KeyModifiers.None)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    e.Handled = true;
                    Clear();
                    return;
                case Key.Back when !_editor.IsReadOnly:
                    e.Handled = true;
                    Apply(MultiCursor.Backspace(Text, _carets));
                    return;
                case Key.Delete when !_editor.IsReadOnly:
                    e.Handled = true;
                    Apply(MultiCursor.Delete(Text, _carets));
                    return;
                case Key.Enter when !_editor.IsReadOnly:
                    e.Handled = true;
                    Apply(MultiCursor.Insert(_carets, _newline()));
                    return;
                case Key.Tab when !_editor.IsReadOnly:
                    e.Handled = true;
                    Apply(MultiCursor.Insert(_carets, _editor.Options.IndentationString));
                    return;
            }
        }

        if (e.KeyModifiers == KeyModifiers.Control)
        {
            switch (e.Key)
            {
                case Key.C:
                    e.Handled = true;
                    _ = CopyAsync(cut: false);
                    return;
                case Key.X when !_editor.IsReadOnly:
                    e.Handled = true;
                    _ = CopyAsync(cut: true);
                    return;
                case Key.V when !_editor.IsReadOnly:
                    e.Handled = true;
                    _ = PasteAsync();
                    return;
                case Key.A or Key.Z or Key.Y:
                    Clear(); // select all / undo / redo: the editor does them with one caret
                    return;
            }
        }
    }

    private async Task CopyAsync(bool cut)
    {
        if (TopLevelClipboard() is not { } clipboard)
        {
            return;
        }

        await clipboard.SetTextAsync(MultiCursor.CopyText(Text, _carets, _newline()));
        if (cut)
        {
            // Empty carets cut nothing (copying them took the whole line, like a single caret's Ctrl+C).
            Apply(MultiCursor.Insert(_carets, ""));
        }
    }

    /// <summary>As many lines as carets: one line each; otherwise the whole text at every caret.</summary>
    private async Task PasteAsync()
    {
        if (TopLevelClipboard() is not { } clipboard || await clipboard.TryGetTextAsync() is not { } text || !IsActive)
        {
            return;
        }

        var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        // The carets top to bottom get the lines top to bottom.
        var byPosition = _carets.Select((c, i) => (c, i)).OrderBy(p => p.c.Start).ToList();
        IReadOnlyList<string>? perCaret = null;
        if (lines.Length == _carets.Count)
        {
            var slots = new string[_carets.Count];
            for (var k = 0; k < byPosition.Count; k++)
            {
                slots[byPosition[k].i] = lines[k];
            }

            perCaret = slots;
        }

        Apply(MultiCursor.Insert(_carets, text, perCaret));
    }

    private IClipboard? TopLevelClipboard() => Avalonia.Controls.TopLevel.GetTopLevel(_editor)?.Clipboard;

    /// <summary>Alt+click adds a caret where clicked (Shift+Alt+drag stays the editor's column selection).</summary>
    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Alt || !e.GetCurrentPoint(_editor.TextArea).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var view = _editor.TextArea.TextView;
        var point = e.GetPosition(view) + view.ScrollOffset;
        if (view.GetPosition(point) is not { } position)
        {
            return;
        }

        e.Handled = true;
        var offset = Document.GetOffset(position.Location);
        var carets = Current();
        var existing = carets.FindIndex(c => c.IsEmpty && c.Caret == offset);
        if (existing >= 0 && carets.Count > 1)
        {
            carets.RemoveAt(existing); // Alt+click on a caret removes it
        }
        else
        {
            carets.Add(CaretRange.At(offset));
        }

        Set(MultiCursor.Normalize(carets));
        if (!IsActive)
        {
            Clear();
        }
    }

    /// <summary>Draws the carets and selections other than the main one (the editor draws that one).</summary>
    private sealed class Renderer(MultiCursorController owner) : IBackgroundRenderer
    {
        // The selection layer: AvaloniaEdit draws background renderers there for sure (under the text, so a thin caret bar is fine).
        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (!owner.IsActive || !textView.VisualLinesValid)
            {
                return;
            }

            var area = owner._editor.TextArea;
            var selection = area.SelectionBrush;
            var caretBrush = owner._editor.Foreground ?? Brushes.White;
            var length = owner.Document.TextLength;
            var first = textView.VisualLines.First().FirstDocumentLine.Offset;
            var last = textView.VisualLines.Last().LastDocumentLine.EndOffset;
            foreach (var caret in owner._carets.Take(owner._carets.Count - 1))
            {
                if (caret.End < first || caret.Start > last || caret.End > length)
                {
                    continue; // off screen
                }

                if (!caret.IsEmpty && selection is not null)
                {
                    foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = caret.Start, EndOffset = caret.End }, false))
                    {
                        drawingContext.FillRectangle(selection, rect);
                    }
                }

                var location = owner.Document.GetLocation(caret.Caret);
                var top = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineTop) - textView.ScrollOffset;
                var bottom = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineBottom) - textView.ScrollOffset;
                drawingContext.FillRectangle(caretBrush, new Rect(top.X, top.Y, 1.5, bottom.Y - top.Y));
            }
        }
    }
}
