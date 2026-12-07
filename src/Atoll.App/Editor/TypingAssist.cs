using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using Atoll.Core.Editing;
using Atoll.Core.Languages;

namespace Atoll.App.Editor;

/// <summary>
/// Applies <see cref="TypingRules"/> in the editor: closes brackets and quotes, wraps a selection,
/// steps over closing characters, removes empty pairs with Backspace, indents on Enter and
/// dedents a line when its closing bracket is typed; toggles comments (<see cref="CommentRules"/>).
/// The rules are those of the language at the caret (HTML outside &lt;?php ?&gt; in a PHP file).
/// Each change is one undo step.
/// </summary>
public sealed class TypingAssist
{
    private readonly TextEditor _editor;
    private readonly Func<int, (LanguageConfiguration Config, ScopeContext Scope)> _contextAt;

    private readonly Func<bool> _completionOpen;

    /// <param name="contextAt">Language configuration and scope (string, comment) at an offset.</param>
    /// <param name="completionOpen">The completion list is open: Enter belongs to it, not to the smart new line.</param>
    public TypingAssist(TextEditor editor, Func<int, (LanguageConfiguration Config, ScopeContext Scope)> contextAt, Func<bool> completionOpen)
    {
        _editor = editor;
        _contextAt = contextAt;
        _completionOpen = completionOpen;
        editor.TextArea.TextEntering += OnTextEntering;
        // On the TextEditor: AvaloniaEdit's Enter key binding on the TextArea would insert its own new line first.
        editor.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    private TextArea Area => _editor.TextArea;

    private string IndentUnit => _editor.Options.IndentationString;

    private bool CanAssist => !_editor.IsReadOnly && _editor.Document is not null;

    private (LanguageConfiguration Config, ScopeContext Scope) ContextAt(int offset)
    {
        try
        {
            return _contextAt(offset);
        }
        catch (Exception)
        {
            return (LanguageConfiguration.Default, new ScopeContext("plaintext", false, false));
        }
    }

    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        if (!CanAssist || e.Text is not { Length: 1 } text || Area.Selection is RectangleSelection)
        {
            return;
        }

        var doc = _editor.Document;
        var typed = text[0];
        var selection = Area.Selection;
        var caret = Area.Caret.Offset;
        var (prev, next) = Around(doc, caret);
        var (config, scope) = ContextAt(caret);

        if (selection.IsEmpty)
        {
            var line = doc.GetLineByOffset(caret);
            var before = doc.GetText(line.Offset, caret - line.Offset);
            // XML / HTML: ">" after an opening tag also inserts its closing tag, the caret stays between them.
            if (typed == '>' && !scope.InComment && TagRules.AppliesTo(scope.Language))
            {
                var from = Math.Max(0, caret - TagRules.MaxTagLength);
                var after = doc.GetText(caret, Math.Min(200, doc.TextLength - caret));
                if (TagRules.ClosingTagOnGreaterThan(doc.GetText(from, caret - from), after, scope.Language) is { } closing)
                {
                    using (doc.RunUpdate())
                    {
                        doc.Insert(caret, ">" + closing);
                    }

                    Area.Caret.Offset = caret + 1;
                    e.Handled = true;
                    return;
                }
            }

            if (TypingRules.LongPairClose(before, typed, next, config, scope.InString, scope.InComment) is { } longClose)
            {
                using (doc.RunUpdate())
                {
                    doc.Insert(caret, typed + longClose);
                }

                Area.Caret.Offset = caret + 1;
                e.Handled = true;
                return;
            }
        }

        switch (TypingRules.OnType(typed, prev, next, !selection.IsEmpty, config, scope.InString, scope.InComment))
        {
            case TypeAction.Overtype:
                Area.Caret.Offset = caret + 1;
                e.Handled = true;
                return;

            case TypeAction.InsertPair:
                using (doc.RunUpdate())
                {
                    doc.Insert(caret, typed + TypingRules.ClosingFor(typed, config));
                }

                Area.Caret.Offset = caret + 1;
                e.Handled = true;
                return;

            case TypeAction.WrapSelection:
            {
                var segment = selection.SurroundingSegment;
                var inner = doc.GetText(segment);
                using (doc.RunUpdate())
                {
                    doc.Replace(segment.Offset, segment.Length, typed + inner + TypingRules.SurroundingFor(typed, config));
                }

                // Keep the wrapped text selected, so typing another bracket wraps again.
                var start = segment.Offset + 1;
                Area.Selection = Selection.Create(Area, start, start + inner.Length);
                Area.Caret.Offset = start + inner.Length;
                e.Handled = true;
                return;
            }

            default:
                if (TypingRules.IsCloser(typed, config) && selection.IsEmpty)
                {
                    DedentLineFor(doc, caret, typed, e);
                }

                return;
        }
    }

    /// <summary>Typing "}" on a whitespace-only line moves it one level left.</summary>
    private void DedentLineFor(TextDocument doc, int caret, char closer, TextInputEventArgs e)
    {
        var line = doc.GetLineByOffset(caret);
        var before = doc.GetText(line.Offset, caret - line.Offset);
        if (TypingRules.DedentBeforeCloser(before, IndentUnit) is not { } indent)
        {
            return;
        }

        using (doc.RunUpdate())
        {
            doc.Replace(line.Offset, before.Length, indent + closer);
        }

        Area.Caret.Offset = line.Offset + indent.Length + 1;
        e.Handled = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!CanAssist || e.KeyModifiers != KeyModifiers.None || !Area.Selection.IsEmpty || e.Handled)
        {
            return;
        }

        if (e.Key == Key.Enter && _completionOpen())
        {
            return; // the completion list inserts the selected item
        }

        var doc = _editor.Document;
        var caret = Area.Caret.Offset;

        if (e.Key == Key.Enter)
        {
            var line = doc.GetLineByOffset(caret);
            var before = doc.GetText(line.Offset, caret - line.Offset);
            var after = doc.GetText(caret, line.EndOffset - caret);
            var previous = line.PreviousLine is { } p ? doc.GetText(p.Offset, p.Length) : "";
            var newLine = TextUtilities.GetNewLineFromDocument(doc, line.LineNumber);
            var edit = TypingRules.OnEnter(before, after, newLine, IndentUnit, ContextAt(caret).Config, previous);

            using (doc.RunUpdate())
            {
                doc.Replace(caret, edit.RemoveAfter, edit.Insert);
            }

            Area.Caret.Offset = caret + edit.CaretOffset;
            Area.Caret.BringCaretToView();
            e.Handled = true;
        }
        else if (e.Key == Key.Back && caret > 0 && caret < doc.TextLength)
        {
            if (TypingRules.DeletesPair(doc.GetCharAt(caret - 1), doc.GetCharAt(caret), ContextAt(caret).Config))
            {
                doc.Remove(caret - 1, 2);
                e.Handled = true;
            }
        }
    }

    // ---------- Comments ----------

    /// <summary>
    /// Ctrl+/: comments the lines of the selection (or the caret line) out, or back in. Languages
    /// without line comments (HTML, CSS) get a block comment. False when the language has no comments.
    /// </summary>
    public bool ToggleLineComment() => ToggleLineComment(allowBlock: true);

    private bool ToggleLineComment(bool allowBlock)
    {
        if (!CanAssist)
        {
            return false;
        }

        var doc = _editor.Document;
        var (first, last) = SelectedLines(doc);
        var config = ContextAt(FirstTextOffset(doc, first) + 1).Config;
        if (config.LineComment is not { } token)
        {
            return allowBlock && config.BlockComment is not null && ToggleBlockComment(allowLine: false);
        }

        var lines = new List<DocumentLine>();
        for (var line = first; line is not null && line.LineNumber <= last.LineNumber; line = line.NextLine)
        {
            lines.Add(line);
        }

        var texts = lines.Select(l => doc.GetText(l.Offset, l.Length)).ToList();
        var changed = CommentRules.ToggleLineComment(texts, token);
        var hadSelection = !Area.Selection.IsEmpty;
        var caret = Area.Caret.Offset;
        var caretLine = doc.GetLineByOffset(caret);
        var caretColumn = caret - caretLine.Offset;
        var caretLineIndex = caretLine.LineNumber - first.LineNumber;

        using (doc.RunUpdate())
        {
            for (var i = lines.Count - 1; i >= 0; i--)
            {
                if (changed[i] != texts[i])
                {
                    doc.Replace(lines[i].Offset, lines[i].Length, changed[i]);
                }
            }
        }

        if (hadSelection)
        {
            var start = doc.GetLineByNumber(first.LineNumber);
            var end = doc.GetLineByNumber(last.LineNumber);
            Area.Selection = Selection.Create(Area, start.Offset, end.EndOffset);
            Area.Caret.Offset = end.EndOffset;
        }
        else if (caretLineIndex is >= 0 && caretLineIndex < lines.Count)
        {
            var line = doc.GetLineByNumber(caretLine.LineNumber);
            var shift = changed[caretLineIndex].Length - texts[caretLineIndex].Length;
            Area.Caret.Offset = line.Offset + Math.Clamp(caretColumn + shift, 0, line.Length);
        }

        return true;
    }

    /// <summary>
    /// Shift+Alt+A: wraps the selection (or the caret line's text) in a block comment, or unwraps it.
    /// Languages without block comments get line comments. False when the language has no comments.
    /// </summary>
    public bool ToggleBlockComment() => ToggleBlockComment(allowLine: true);

    private bool ToggleBlockComment(bool allowLine)
    {
        if (!CanAssist)
        {
            return false;
        }

        var doc = _editor.Document;
        int start, length;
        if (Area.Selection.IsEmpty || Area.Selection is RectangleSelection)
        {
            var line = doc.GetLineByOffset(Area.Caret.Offset);
            start = line.Offset;
            length = line.Length;
        }
        else
        {
            var segment = Area.Selection.SurroundingSegment;
            start = segment.Offset;
            length = segment.Length;
        }

        var text = doc.GetText(start, length);
        var config = ContextAt(start + (text.Length - text.TrimStart().Length) + 1).Config;
        if (config.BlockComment is not { } block)
        {
            return allowLine && config.LineComment is not null && ToggleLineComment(allowBlock: false);
        }

        if (text.Trim().Length == 0)
        {
            return true; // nothing to comment
        }

        var changed = CommentRules.ToggleBlockComment(text, block.Open, block.Close);
        using (doc.RunUpdate())
        {
            doc.Replace(start, length, changed);
        }

        var lead = changed.Length - changed.TrimStart().Length;
        var body = changed.Trim().Length;
        Area.Selection = Selection.Create(Area, start + lead, start + lead + body);
        Area.Caret.Offset = start + lead + body;
        return true;
    }

    /// <summary>
    /// Lines touched by the selection; a selection ending at the very start of a line does not
    /// include that line (as when whole lines are selected with Shift+Down).
    /// </summary>
    private (DocumentLine First, DocumentLine Last) SelectedLines(TextDocument doc)
    {
        if (Area.Selection.IsEmpty)
        {
            var line = doc.GetLineByOffset(Area.Caret.Offset);
            return (line, line);
        }

        var segment = Area.Selection.SurroundingSegment;
        var first = doc.GetLineByOffset(segment.Offset);
        var last = doc.GetLineByOffset(segment.EndOffset);
        if (last.LineNumber > first.LineNumber && segment.EndOffset == last.Offset)
        {
            last = last.PreviousLine;
        }

        return (first, last);
    }

    private static int FirstTextOffset(TextDocument doc, DocumentLine line)
    {
        var text = doc.GetText(line.Offset, line.Length);
        return line.Offset + (text.Length - text.TrimStart().Length);
    }

    /// <summary>Characters around the caret; line breaks and document edges are '\0'.</summary>
    private static (char Prev, char Next) Around(TextDocument doc, int caret)
    {
        var prev = caret > 0 ? doc.GetCharAt(caret - 1) : '\0';
        var next = caret < doc.TextLength ? doc.GetCharAt(caret) : '\0';
        return (prev is '\r' or '\n' ? '\0' : prev, next is '\r' or '\n' ? '\0' : next);
    }
}
