using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Atoll.Core.Editing;
using Atoll.Sdk;

namespace Atoll.App.Editor;

/// <summary>
/// The completion list of the editor. Asks every registered provider (words, snippets, language
/// servers...), filters and sorts the items by the typed prefix and shows them under the word.
/// Opens by itself after two word characters or a provider's trigger character; Ctrl+Space opens
/// it on demand. ↑↓ choose, Enter/Tab insert, Esc closes. Snippets get Tab navigation.
/// </summary>
public sealed class CodeCompletionController
{
    private const int MinPrefixForAutoOpen = 2;
    private const int MaxRows = 100;

    private readonly TextEditor _editor;
    private readonly Popup _popup;
    private readonly ListBox _list;
    private readonly EditorService _service;
    private readonly Func<int, IReadOnlyList<string>> _scopesAt;
    private readonly ObservableCollection<CodeCompletionRow> _rows = new();
    private List<CodeCompletionItem> _items = new();

    /// <summary>What was picked recently, shared by all editors for the session: it comes first next time.</summary>
    private static readonly CompletionHistory History = new();
    private CancellationTokenSource? _requestCts;
    private SnippetSession? _snippet;
    private int _wordStart;

    /// <summary>
    /// Where the caret was when a provider made an item of all that was typed (<see cref="CodeCompletionItem.DependsOnTypedText"/>),
    /// or -1. The next character asks again, even the first of a word: "ul>li" goes on as "ul>li>a".
    /// </summary>
    private int _abbreviationEnd = -1;
    private bool _editing;

    private readonly CompletionDocsView _docs;

    /// <summary>Which provider gave each item of the current list (by reference), for resolving it.</summary>
    private Dictionary<CodeCompletionItem, ICodeCompletionProvider> _providerOf = new(ReferenceEqualityComparer.Instance);

    /// <summary>Items of the current list already filled in by their provider (kept while the prefix changes).</summary>
    private readonly Dictionary<CodeCompletionItem, CodeCompletionItem> _resolved = new(ReferenceEqualityComparer.Instance);

    private CancellationTokenSource? _resolveCts;

    /// <param name="scopesAt">Syntax scopes at an offset (for the language and comment/string context).</param>
    public CodeCompletionController(TextEditor editor, Popup popup, ListBox list, EditorService service,
        Func<int, IReadOnlyList<string>> scopesAt, CompletionDocsView docs)
    {
        _editor = editor;
        _popup = popup;
        _list = list;
        _service = service;
        _scopesAt = scopesAt;
        _docs = docs;
        _list.ItemsSource = _rows;
        _list.SelectionChanged += (_, _) => _ = ShowDetailsAsync();

        var area = editor.TextArea;
        area.TextEntering += OnTextEntering;
        area.TextEntered += OnTextEntered;
        // On the TextEditor, not the TextArea: AvaloniaEdit's own key bindings (Enter → new line) run on
        // the TextArea before its instance handlers, so Enter would never reach the list there.
        editor.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        area.Caret.PositionChanged += (_, _) => OnCaretMoved();
        area.TextView.ScrollOffsetChanged += (_, _) => Close();
    }

    /// <summary>A provider failed; shown in the status bar.</summary>
    public event Action<Exception>? Error;

    public bool IsOpen => _popup.IsOpen;

    private TextArea Area => _editor.TextArea;

    private EditorDocument? ActiveDocument => _service.Active as EditorDocument;

    /// <summary>Closes the list and forgets a running snippet (another tab was activated).</summary>
    public void Reset()
    {
        Close();
        _snippet = null;
    }

    public void Close()
    {
        _requestCts?.Cancel();
        _resolveCts?.Cancel();
        _items = new List<CodeCompletionItem>();
        _resolved.Clear();
        _rows.Clear();
        _docs.Hide();
        if (_popup.IsOpen)
        {
            _popup.IsOpen = false;
        }
    }

    public void Accept(CodeCompletionRow row)
    {
        var document = _editor.Document;
        var caret = Area.Caret.Offset;
        if (caret < _wordStart || ActiveDocument is not { } active)
        {
            Close();
            return;
        }

        History.Record(row.Item);

        var wordStart = _wordStart;
        var item = row.Item;
        var resolver = !row.IsResolved && _providerOf.TryGetValue(row.Original, out var provider) ? provider as ICodeCompletionResolver : null;
        var original = row.Original;
        if (item.ReplacesBefore is { Length: > 0 } before)
        {
            var from = wordStart - before.Length;
            if (from < 0 || document.GetText(from, before.Length) != before)
            {
                Close();
                return;
            }

            wordStart = from;
        }

        Close();

        _editing = true;
        try
        {
            if (item.IsSnippet)
            {
                var line = document.GetLineByOffset(wordStart);
                var lineText = document.GetText(line.Offset, line.Length);
                var lineIndent = lineText[..(lineText.Length - lineText.TrimStart(' ', '\t').Length)];
                var newLine = TextUtilities.GetNewLineFromDocument(document, line.LineNumber);
                var snippet = SnippetParser.Parse(item.InsertText, newLine, lineIndent, _editor.Options.IndentationString,
                    SnippetVariables.ForFile(active.FilePath, DateTime.Now));

                using (document.RunUpdate())
                {
                    document.Replace(wordStart, caret - wordStart, snippet.Text);
                }

                Area.Caret.Offset = wordStart + snippet.Text.Length;
                if (snippet.TabStops.Count > 0)
                {
                    var session = new SnippetSession(Area, wordStart, snippet);
                    _snippet = session.MoveNext() ? session : null;
                }
            }
            else
            {
                using (document.RunUpdate())
                {
                    document.Replace(wordStart, caret - wordStart, item.InsertText);
                }

                Area.Caret.Offset = wordStart + item.InsertText.Length;
            }

            ApplyAdditionalEdits(item.AdditionalEdits, wordStart);
            Area.Caret.BringCaretToView();
        }
        finally
        {
            _editing = false;
        }

        // The server may give the auto-import only on resolve (TypeScript does): ask now and add it then.
        if (resolver is not null && item.AdditionalEdits is null)
        {
            _ = ApplyEditsAfterResolveAsync(resolver, original, document, wordStart);
        }
    }

    private async Task ApplyEditsAfterResolveAsync(ICodeCompletionResolver resolver, CodeCompletionItem original, TextDocument document,
        int wordStart)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var resolved = await resolver.ResolveAsync(original, timeout.Token);
            if (resolved.AdditionalEdits is { Count: > 0 } edits && ReferenceEquals(_editor.Document, document))
            {
                _editing = true;
                try
                {
                    ApplyAdditionalEdits(edits, wordStart);
                }
                finally
                {
                    _editing = false;
                }
            }
        }
        catch (Exception)
        {
            // No import from the server: the inserted name stays as it is.
        }
    }

    /// <summary>
    /// Applies a completion item's extra edits (an import at the top) in one undo step. Only edits
    /// before the inserted word are applied (that is where imports go), from the last to the first, so
    /// earlier positions stay valid.
    /// </summary>
    private void ApplyAdditionalEdits(IReadOnlyList<CompletionTextEdit>? edits, int insertedAt)
    {
        if (edits is not { Count: > 0 })
        {
            return;
        }

        var document = _editor.Document;
        var ranges = edits
            .Select(e => (Start: OffsetOf(document, e.StartLine, e.StartCharacter), End: OffsetOf(document, e.EndLine, e.EndCharacter), e.NewText))
            .Where(r => r.Start <= r.End && r.End <= insertedAt)
            .OrderByDescending(r => r.Start)
            .ToList();
        if (ranges.Count == 0)
        {
            return;
        }

        using (document.RunUpdate())
        {
            foreach (var (start, end, text) in ranges)
            {
                document.Replace(start, end - start, text);
            }
        }
    }

    /// <summary>Zero-based LSP line/character → offset, clamped to the document.</summary>
    private static int OffsetOf(TextDocument document, int line, int character)
    {
        if (line >= document.LineCount)
        {
            return document.TextLength;
        }

        var documentLine = document.GetLineByNumber(Math.Max(0, line) + 1);
        return documentLine.Offset + Math.Clamp(character, 0, documentLine.Length);
    }

    // ---------- Input ----------

    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        // A non-word character ends the word: close the list (a trigger character reopens it). When the
        // server named it a commit character of the selected item ("console" + "."), the item goes in first.
        if (IsOpen && e.Text is { Length: > 0 } text && !CompletionRanking.IsWordChar(text[0]))
        {
            if (_list.SelectedItem is CodeCompletionRow row && row.Item.CommitCharacters?.Contains(text[0]) == true
                && !row.Item.IsSnippet && Area.Caret.Offset > _wordStart)
            {
                Accept(row); // the typed character is inserted after it as usual
                return;
            }

            Close();
        }
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (_editor.IsReadOnly || e.Text is not { Length: > 0 } text || ActiveDocument is null)
        {
            return;
        }

        var typed = text[^1];
        if (CompletionRanking.IsWordChar(typed))
        {
            var start = CurrentWordStart();
            var length = Area.Caret.Offset - start;
            if (_abbreviationEnd == Area.Caret.Offset - 1 || (!IsOpen &&
                    // "li*3": the number after "*" is one character long
                    (length >= MinPrefixForAutoOpen || (start > 0 && char.IsAsciiDigit(typed) && _editor.Document.GetCharAt(start - 1) == '*'))))
            {
                _ = RequestAsync(null, explicitRequest: false);
            }
        }
        else if (_service.CompletionProviders.Any(p => p.TriggerCharacters.Contains(typed)))
        {
            _ = RequestAsync(typed, explicitRequest: false);
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {


        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control)
        {
            if (!_editor.IsReadOnly)
            {
                _ = RequestAsync(null, explicitRequest: true);
            }

            e.Handled = true;
            return;
        }

        if (IsOpen && e.KeyModifiers == KeyModifiers.None)
        {
            switch (e.Key)
            {
                case Key.Down:
                    MoveSelection(+1);
                    e.Handled = true;
                    return;
                case Key.Up:
                    MoveSelection(-1);
                    e.Handled = true;
                    return;
                case Key.PageDown:
                    MoveSelection(+8);
                    e.Handled = true;
                    return;
                case Key.PageUp:
                    MoveSelection(-8);
                    e.Handled = true;
                    return;
                case Key.Enter:
                case Key.Tab:
                    if (_list.SelectedItem is CodeCompletionRow row)
                    {
                        Accept(row);
                        e.Handled = true;
                    }

                    return;
                case Key.Escape:
                    Close();
                    e.Handled = true;
                    return;
            }
        }

        if (_snippet is { } snippet)
        {
            if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None)
            {
                if (!snippet.MoveNext())
                {
                    _snippet = null;
                }

                e.Handled = true;
            }
            else if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.Shift)
            {
                snippet.MovePrevious();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                _snippet = null;
            }
        }
    }

    private void OnCaretMoved()
    {
        if (IsOpen && !_editing)
        {
            Refilter(keepEmpty: false);
        }
    }

    private void MoveSelection(int delta)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        var index = Math.Clamp(_list.SelectedIndex + delta, 0, _rows.Count - 1);
        _list.SelectedIndex = index;
        _list.ScrollIntoView(index);
    }

    // ---------- Asking the providers ----------

    private async Task RequestAsync(char? trigger, bool explicitRequest)
    {
        if (ActiveDocument is not { } document)
        {
            return;
        }

        _requestCts?.Cancel();
        var cts = _requestCts = new CancellationTokenSource();

        var caret = Area.Caret.Offset;
        var wordStart = CurrentWordStart();
        var prefix = _editor.Document.GetText(wordStart, caret - wordStart);
        var context = ScopeContext.FromScopes(_scopesAt(caret), document.LanguageId);
        var before = _editor.Document.GetText(Math.Max(0, wordStart - 3), Math.Min(3, wordStart));
        var request = new CodeCompletionRequest(document, caret, wordStart, prefix, trigger, explicitRequest, context, before);

        var providers = _service.CompletionProviders.ToList();
        var results = await Task.WhenAll(providers.Select(p => AskAsync(p, request, cts.Token)));
        if (cts.IsCancellationRequested || !ReferenceEquals(ActiveDocument, document) || Area.Caret.Offset < wordStart)
        {
            return;
        }

        var providerOf = new Dictionary<CodeCompletionItem, ICodeCompletionProvider>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < providers.Count; i++)
        {
            foreach (var item in results[i])
            {
                providerOf[item] = providers[i];
            }
        }

        _providerOf = providerOf;
        _resolved.Clear();
        _items = results.SelectMany(r => r).ToList();
        var abbreviation = _items.Any(i => i.DependsOnTypedText);
        _abbreviationEnd = abbreviation ? caret : -1;
        if (abbreviation && Area.Caret.Offset > caret)
        {
            // More was typed while the providers thought: the answer is for the shorter abbreviation.
            _ = RequestAsync(null, explicitRequest);
            return;
        }

        _wordStart = wordStart;
        Refilter(keepEmpty: explicitRequest || trigger is not null);
    }

    private async Task<IReadOnlyList<CodeCompletionItem>> AskAsync(ICodeCompletionProvider provider,
        CodeCompletionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await provider.GetCompletionsAsync(request, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return Array.Empty<CodeCompletionItem>();
        }
        catch (Exception ex)
        {
            Error?.Invoke(ex);
            return Array.Empty<CodeCompletionItem>();
        }
    }

    /// <summary>Shows the items that match the text between the word start and the caret.</summary>
    /// <param name="keepEmpty">Show the list even for an empty prefix (Ctrl+Space, after ".").</param>
    private void Refilter(bool keepEmpty)
    {
        var caret = Area.Caret.Offset;
        var document = _editor.Document;
        if (caret < _wordStart || caret > document.TextLength)
        {
            Close();
            return;
        }

        var prefix = document.GetText(_wordStart, caret - _wordStart);
        if (!prefix.All(CompletionRanking.IsWordChar) || (prefix.Length == 0 && !keepEmpty && !IsOpen))
        {
            Close();
            return;
        }

        var filtered = CompletionRanking.Filter(prefix, _items, MaxRows, History);
        if (filtered.Count == 0)
        {
            Close();
            return;
        }

        var selectedLabel = (_list.SelectedItem as CodeCompletionRow)?.Label;
        _rows.Clear();
        foreach (var item in filtered)
        {
            var row = new CodeCompletionRow(item);
            if (_resolved.TryGetValue(item, out var resolved))
            {
                row.Item = resolved;
                row.IsResolved = true;
            }

            _rows.Add(row);
        }

        // Keep the user's choice while typing; a fresh list starts at the item the server preselects, else at the top.
        var keep = selectedLabel is null || !IsOpen ? -1 : filtered.FindIndex(i => i.Label == selectedLabel);
        _list.SelectedIndex = keep >= 0 ? keep : Math.Max(0, filtered.FindIndex(i => i.Preselect));
        _list.ScrollIntoView(_list.SelectedIndex);

        if (!_popup.IsOpen)
        {
            Place();
            _popup.IsOpen = true;
        }
    }

    /// <summary>
    /// Shows the selected item's type and documentation next to the list; when its provider can fill
    /// in more (LSP completionItem/resolve), asks for it after a short pause (arrowing through the list
    /// does not send a request per row) and updates the row and the island.
    /// </summary>
    private async Task ShowDetailsAsync()
    {
        _resolveCts?.Cancel();
        if (_list.SelectedItem is not CodeCompletionRow row)
        {
            _docs.Hide();
            return;
        }

        var language = ActiveDocument?.LanguageId;
        _docs.Show(row.Item, language);
        KeepInsideWindow();
        if (row.IsResolved || !_providerOf.TryGetValue(row.Original, out var provider) || provider is not ICodeCompletionResolver resolver)
        {
            return;
        }

        var cts = _resolveCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(40, cts.Token);
            var resolved = await resolver.ResolveAsync(row.Original, cts.Token);
            _resolved[row.Original] = resolved;
            row.IsResolved = true;
            row.Item = resolved;
            if (!cts.IsCancellationRequested && ReferenceEquals(_list.SelectedItem, row))
            {
                _docs.Show(resolved, language);
                KeepInsideWindow();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            // No details from the server: the list works without them.
        }
    }

    /// <summary>Under the line, aligned with the start of the word.</summary>
    private void Place()
    {
        var textView = Area.TextView;
        var location = _editor.Document.GetLocation(_wordStart);
        var point = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineTop) - textView.ScrollOffset;
        _popup.PlacementTarget = textView;
        _popup.PlacementRect = new Rect(Math.Max(0, point.X - 30), point.Y, 1, textView.DefaultLineHeight);
        _popup.Placement = PlacementMode.AnchorAndGravity;
        _popup.PlacementAnchor = PopupAnchor.BottomLeft;
        _popup.PlacementGravity = PopupGravity.BottomRight;
        _popup.HorizontalOffset = 0;
    }

    /// <summary>
    /// The details island appears after the list is open and widens the popup; Avalonia does not move an
    /// open popup when it grows, so near the right edge the island was cut off. Shifts it left to fit.
    /// </summary>
    private void KeepInsideWindow()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_popup.IsOpen || _popup.Child is not Control child || TopLevel.GetTopLevel(_editor) is not { } top
                || !child.IsVisible || child.Bounds.Width <= 0)
            {
                return;
            }

            // The popup is its own window: compare on the screen with the right edge of the IDE window.
            var childLeft = child.PointToScreen(default).X;
            var childRight = child.PointToScreen(new Point(child.Bounds.Width, 0)).X;
            var windowLeft = top.PointToScreen(default).X;
            var windowRight = top.PointToScreen(new Point(top.Bounds.Width, 0)).X;
            var overflow = Math.Min(childRight - windowRight, childLeft - windowLeft) / top.RenderScaling;
            if (overflow > 0.5)
            {
                _popup.HorizontalOffset -= overflow;
            }
        }, DispatcherPriority.Loaded);
    }

    private int CurrentWordStart()
    {
        var document = _editor.Document;
        var start = Area.Caret.Offset;
        while (start > 0 && CompletionRanking.IsWordChar(document.GetCharAt(start - 1)))
        {
            start--;
        }

        return start;
    }
}
