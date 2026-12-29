using System;
using System.Collections.Generic;
using System.Linq;
using AvaloniaEdit.Document;
using Atoll.Core.Editing;
using Atoll.Sdk;

namespace Atoll.App.Editor;

/// <summary>An open file as plugins see it (<see cref="IEditorDocument"/>), over the editor's TextDocument.</summary>
public sealed class EditorDocument : IEditorDocument
{
    private readonly TextDocument _document;
    private readonly Func<int> _caret;
    private readonly Func<(int, int)>? _selection;
    private (int Line, int Character, int EndLine, int EndCharacter) _beforeChange;

    /// <param name="languageId">From the language plugins, else the built-in table (see LanguageRegistry.LanguageIdFor).</param>
    /// <param name="caret">Current caret offset of this document (live while its tab is active).</param>
    /// <param name="selection">Current selection (start, length) where the document is shown.</param>
    public EditorDocument(string path, string languageId, TextDocument document, Func<int> caret, Func<(int, int)>? selection = null)
    {
        _selection = selection;
        FilePath = path;
        LanguageId = languageId;
        _document = document;
        _caret = caret;
        document.Changing += OnChanging;
        document.Changed += OnChanged;
        Diagnostics = new TextSegmentCollection<DiagnosticSegment>(document);
    }

    /// <summary>Line and column (from 1) of an offset in the text, for the Problems panel.</summary>
    public (int Line, int Column) LocationOf(int offset)
    {
        var location = _document.GetLocation(Math.Clamp(offset, 0, _document.TextLength));
        return (location.Line, location.Column);
    }

    /// <summary>Problems reported by plugins; the collection keeps their offsets in step with edits.</summary>
    public TextSegmentCollection<DiagnosticSegment> Diagnostics { get; }

    /// <summary>The diagnostics changed (to redraw and update the status bar).</summary>
    public event Action? DiagnosticsChanged;

    public string FilePath { get; }
    public string LanguageId { get; }
    public int Version { get; private set; } = 1;
    public int Length => _document.TextLength;
    public int CaretOffset => _caret();

    public (int Start, int Length) Selection => _selection?.Invoke() ?? (_caret(), 0);

    public event Action<IEditorDocument, DocumentChange>? Changed;

    public string GetText() => _document.Text;

    public string GetText(int offset, int length) => _document.GetText(offset, length);

    public (int Line, int Character) GetPosition(int offset)
    {
        var location = _document.GetLocation(Math.Clamp(offset, 0, _document.TextLength));
        return (location.Line - 1, location.Column - 1);
    }

    public int GetOffset(int line, int character)
    {
        if (line >= _document.LineCount)
        {
            return _document.TextLength;
        }

        var documentLine = _document.GetLineByNumber(Math.Max(0, line) + 1);
        return documentLine.Offset + Math.Clamp(character, 0, documentLine.Length);
    }

    private readonly Dictionary<string, IReadOnlyList<LineChange>> _lineChanges = new();

    /// <summary>Marks next to the line numbers, from every source.</summary>
    public IEnumerable<LineChange> LineChanges => _lineChanges.Values.SelectMany(c => c);

    /// <summary>The annotation column (blame), or null.</summary>
    public LineAnnotations? Annotations { get; private set; }

    /// <summary>Line marks or annotations changed: redraw the gutter.</summary>
    public event Action? GutterChanged;

    public void SetLineChanges(string source, IReadOnlyList<LineChange> changes)
    {
        if (changes.Count == 0)
        {
            if (!_lineChanges.Remove(source))
            {
                return;
            }
        }
        else
        {
            _lineChanges[source] = changes;
        }

        GutterChanged?.Invoke();
    }

    private readonly Dictionary<string, IReadOnlyList<LineHighlight>> _highlights = new();
    private readonly Dictionary<string, IReadOnlyList<LineActions>> _actions = new();

    public IEnumerable<LineHighlight> LineHighlights => _highlights.Values.SelectMany(h => h);

    public IEnumerable<LineActions> LineActions => _actions.Values.SelectMany(a => a);

    /// <summary>Highlights or line buttons changed: redraw the text.</summary>
    public event Action? DecorationsChanged;

    public void SetLineHighlights(string source, IReadOnlyList<LineHighlight> highlights)
    {
        if (Replace(_highlights, source, highlights))
        {
            DecorationsChanged?.Invoke();
        }
    }

    public void SetLineActions(string source, IReadOnlyList<LineActions> actions)
    {
        if (Replace(_actions, source, actions))
        {
            DecorationsChanged?.Invoke();
        }
    }

    private static bool Replace<T>(Dictionary<string, IReadOnlyList<T>> map, string source, IReadOnlyList<T> items)
    {
        if (items.Count == 0)
        {
            return map.Remove(source);
        }

        map[source] = items;
        return true;
    }

    public void SetAnnotations(LineAnnotations? annotations)
    {
        Annotations = annotations;
        GutterChanged?.Invoke();
    }

    /// <summary>Replaces the diagnostics of one source.</summary>
    public void SetDiagnostics(string source, IReadOnlyList<EditorDiagnostic> diagnostics)
    {
        foreach (var old in Diagnostics.Where(d => d.Source == source).ToList())
        {
            Diagnostics.Remove(old);
        }

        var length = _document.TextLength;
        foreach (var diagnostic in diagnostics)
        {
            var start = Math.Clamp(diagnostic.StartOffset, 0, length);
            var end = Math.Clamp(diagnostic.EndOffset, start, length);
            if (end == start)
            {
                // A point: underline one character (the one before it at the end of the text).
                if (end < length)
                {
                    end++;
                }
                else if (start > 0)
                {
                    start--;
                }
            }

            Diagnostics.Add(new DiagnosticSegment(source, diagnostic.Severity, diagnostic.Message, diagnostic.Code)
            {
                StartOffset = start,
                Length = end - start,
                IsUnnecessary = diagnostic.IsUnnecessary,
                IsDeprecated = diagnostic.IsDeprecated,
            });
        }

        DiagnosticsChanged?.Invoke();
    }

    /// <summary>What the language server says the names are; follows the edits until it says it again.</summary>
    public TextMarks<Atoll.Core.Settings.SemanticKind> SemanticTokens { get; } = new();

    public event Action? SemanticTokensChanged;

    public void SetSemanticTokens(IReadOnlyList<SemanticToken> tokens)
    {
        var marks = new List<(int, int, Atoll.Core.Settings.SemanticKind)>(tokens.Count);
        var kinds = new Dictionary<(string, IReadOnlyList<string>), Atoll.Core.Settings.SemanticKind?>();
        var end = 0;
        foreach (var token in tokens)
        {
            // Servers give one list for each set of modifiers, so few kinds are looked up twice.
            if (!kinds.TryGetValue((token.Type, token.Modifiers), out var kind))
            {
                kinds[(token.Type, token.Modifiers)] = kind = Atoll.Core.Settings.SemanticKind.Of(token.Type, token.Modifiers);
            }

            if (kind is not null && token.StartOffset >= end && token.EndOffset > token.StartOffset && token.EndOffset <= _document.TextLength)
            {
                marks.Add((token.StartOffset, token.EndOffset - token.StartOffset, kind));
                end = token.EndOffset;
            }
        }

        if (SemanticTokens.Replace(marks))
        {
            SemanticTokensChanged?.Invoke();
        }
    }

    /// <summary>The tab was closed: stop listening to the document.</summary>
    public void Detach()
    {
        _document.Changing -= OnChanging;
        _document.Changed -= OnChanged;
        Diagnostics.Disconnect(_document);
        Changed = null;
        GutterChanged = null;
        DecorationsChanged = null;
        DiagnosticsChanged = null;
    }

    private void OnChanging(object? sender, DocumentChangeEventArgs e)
    {
        if (Changed is null)
        {
            return; // nobody listens: do not compute positions on every key
        }

        var (line, character) = GetPosition(e.Offset);
        var (endLine, endCharacter) = GetPosition(e.Offset + e.RemovalLength);
        _beforeChange = (line, character, endLine, endCharacter);
    }

    private void OnChanged(object? sender, DocumentChangeEventArgs e)
    {
        Version++;
        SemanticTokens.Edit(e.Offset, e.RemovalLength, e.InsertionLength,
            joins: e.InsertedText.Text.All(c => char.IsLetterOrDigit(c) || c is '_' or '$'));
        if (Changed is not { } handler)
        {
            return;
        }

        var change = new DocumentChange(e.Offset, e.RemovalLength, e.InsertedText.Text,
            _beforeChange.Line, _beforeChange.Character, _beforeChange.EndLine, _beforeChange.EndCharacter);
        foreach (var single in handler.GetInvocationList())
        {
            try
            {
                ((Action<IEditorDocument, DocumentChange>)single)(this, change);
            }
            catch (Exception)
            {
                // A plugin's handler failed: the edit itself must not.
            }
        }
    }
}
