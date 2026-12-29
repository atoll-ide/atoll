using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using Atoll.App.Editor;
using Atoll.App.Palette;
using Atoll.App.Search;
using Atoll.App.UI;
using Atoll.Core.Editing;
using Atoll.Core.Search;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Language features shared by all languages (through <see cref="ILanguageFeatures"/>): formatting,
/// rename, references and implementations, symbols (breadcrumbs, "@" and "#" in the palette),
/// quick fixes (the light bulb, Ctrl+.), folding and highlighting the symbol under the caret.
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan FeatureTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FormatOnSaveTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Rename and quick fixes may wait for the user: the server can ask a question first (PowerShell does).</summary>
    private static readonly TimeSpan RenameTimeout = TimeSpan.FromMinutes(2);

    private DispatcherTimer _caretIdle = null!;
    private DispatcherTimer _documentIdle = null!;
    private CancellationTokenSource? _caretRequest;
    private CancellationTokenSource? _documentRequest;

    private FoldingManager? _folding { get => _view.Folding; set => _view.Folding = value; }
    private EditorTab? _foldingTab { get => _view.FoldingTab; set => _view.FoldingTab = value; }

    /// <summary>Symbols of the active document at a version (breadcrumbs, "@").</summary>
    private (IEditorDocument Document, int Version, IReadOnlyList<DocumentSymbolInfo> Symbols)? _symbols;

    /// <summary>Quick fixes found at the caret, and the provider they came from.</summary>
    private (IEditorDocument Document, int Version, int Offset, ILanguageFeatures Provider, IReadOnlyList<CodeActionInfo> Actions)? _codeActions;

    private string _breadcrumbKey = "";

    private void InitLanguageFeatures()
    {
        _editorService.EditApplier = ApplyWorkspaceEditAsync;
        InitSemanticColors();
        InitInlayHints();
        _editorService.FeaturesChanged += document =>
        {
            RefreshSemantics(document);
            if (ReferenceEquals(_active?.EditorDocument, document))
            {
                RefreshInlayHints();
            }

            // A server has started for the document: what was cached without it (no symbols, folding by indent) is stale.
            if (ReferenceEquals(_active?.EditorDocument, document))
            {
                _symbols = null;
                _ = RefreshDocumentInfoAsync();
            }
            else if (_symbols is { } s && ReferenceEquals(s.Document, document))
            {
                _symbols = null;
            }
        };
        _caretIdle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _caretIdle.Tick += (_, _) =>
        {
            _caretIdle.Stop();
            _ = OnCaretIdleAsync();
        };
        _documentIdle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _documentIdle.Tick += (_, _) =>
        {
            _documentIdle.Stop();
            _ = RefreshDocumentInfoAsync();
        };

        Command("editor.format", L.T("command.editor.format", "Format Document (or Selection)"), "Shift+Alt+F", () => _ = FormatActiveAsync());
        Command("editor.fixAll", L.T("command.editor.fixAll", "Fix All Linter Problems in the File"), null, () => _ = FixAllActiveAsync());
        Command("editor.rename", L.T("command.editor.rename", "Rename Symbol"), "F2", () => _ = RenameAtCaretAsync());
        Command("nav.references", L.T("command.nav.references", "Find All References"), "Shift+F12", () => _ = FindAtCaretAsync(NavigationKind.References));
        Command("nav.implementation", L.T("command.nav.implementation", "Go to Implementation"), "Ctrl+F12", () => _ = FindAtCaretAsync(NavigationKind.Implementation));
        Command("nav.typeDefinition", L.T("command.nav.typeDefinition", "Go to Type Definition"), null, () => _ = FindAtCaretAsync(NavigationKind.TypeDefinition));
        Command("editor.codeActions", L.T("command.editor.codeActions", "Quick Fixes and Refactoring"), "Ctrl+.", () => _ = ShowCodeActionsAsync());
        Command("palette.fileSymbols", L.T("command.palette.fileSymbols", "Go to Symbol in File"), "Ctrl+R", () => OpenPalette(SymbolPrefix));
        Command("palette.projectSymbols", L.T("command.palette.projectSymbols", "Go to Symbol in Project"), "Ctrl+T", () => OpenPalette(WorkspaceSymbolPrefix));
        Command("palette.goToLine", L.T("command.palette.goToLine", "Go to Line"), "Ctrl+G", () => OpenPalette(LinePrefix));
        Command("editor.fold", L.T("command.editor.fold", "Fold Block"), "Ctrl+Shift+[", () => FoldAtCaret(fold: true));
        Command("editor.unfold", L.T("command.editor.unfold", "Unfold Block"), "Ctrl+Shift+]", () => FoldAtCaret(fold: false));
        Command("editor.foldAll", L.T("command.editor.foldAll", "Fold All"), null, () => FoldAll(fold: true));
        Command("editor.unfoldAll", L.T("command.editor.unfoldAll", "Unfold All"), null, () => FoldAll(fold: false));
    }

    /// <summary>Palette commands of this area.</summary>
    private IEnumerable<PaletteItem> LanguageCommands()
    {
        // The title says what the command will do now, so it is not a registered (rebindable) command.
        yield return new PaletteItem(_settings.FormatOnSave
            ? L.T("command.editor.formatOnSave.off", "Format on Save: Turn Off")
            : L.T("command.editor.formatOnSave.on", "Format on Save: Turn On"), null, null, CommandIcon, ToggleFormatOnSave);
        yield return new PaletteItem(_settings.FixOnSave
            ? L.T("command.editor.fixOnSave.off", "Fix Linter Problems on Save: Turn Off")
            : L.T("command.editor.fixOnSave.on", "Fix Linter Problems on Save: Turn On"), null, null, CommandIcon, ToggleFixOnSave);
    }

    /// <summary>The active file tab with its document for plugins, or null (with a message why).</summary>
    private (EditorTab Tab, EditorDocument Document)? ActiveFile(bool quiet = false)
    {
        if (_active is { Kind: TabKind.File, EditorDocument: { } document } tab)
        {
            return (tab, document);
        }

        if (!quiet)
        {
            StatusText.Text = L.T("language.openCodeFile", "Open a code file");
        }

        return null;
    }

    private static string NoServer => L.T("language.noServer", "there is no language server for this file (or it is still starting)");

    // ---------- Applying edits ----------

    private EditorTab? TabForPath(string path) => FileTab(path);

    /// <summary>See <see cref="IEditorService.ApplyEditAsync"/>.</summary>
    private async Task<int> ApplyWorkspaceEditAsync(WorkspaceEdit edit)
    {
        var changed = 0;
        foreach (var group in edit.Edits.GroupBy(e => e.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            var tab = TabForPath(group.Key);
            if (tab is null && File.Exists(group.Key))
            {
                await OpenFileAsync(group.Key, activate: false);
                tab = TabForPath(group.Key);
            }

            if (tab?.Document is { } document && ApplyEdits(document, group.ToList()) > 0)
            {
                changed++;
            }
        }

        return changed;
    }

    /// <summary>
    /// Applies edits to a document in one undo step. Each edit is narrowed to the part that really
    /// changes, so the caret and folded blocks stay where they were when a formatter rewrites a whole block.
    /// Returns the number of changes made.
    /// </summary>
    private static int ApplyEdits(TextDocument document, IReadOnlyList<FileTextEdit> edits)
    {
        var text = document.Text;
        var count = 0;
        using (document.RunUpdate())
        {
            foreach (var (start, end, newText) in TextEdits.ToRanges(text, edits))
            {
                var (s, e, t) = TextEdits.Narrow(text, start, end, newText);
                if (e == s && t.Length == 0)
                {
                    continue;
                }

                document.Replace(s, e - s, t);
                count++;
            }
        }

        return count;
    }

    // ---------- Formatting ----------

    private void ToggleFormatOnSave()
    {
        _settings.FormatOnSave = !_settings.FormatOnSave;
        SaveSession();
        StatusText.Text = _settings.FormatOnSave
            ? L.T("language.formatOnSave.on", "Format on save is on")
            : L.T("language.formatOnSave.off", "Format on save is off");
    }

    private void ToggleFixOnSave()
    {
        _settings.FixOnSave = !_settings.FixOnSave;
        SaveSession();
        StatusText.Text = _settings.FixOnSave
            ? L.T("language.fixOnSave.on", "Linter problems are fixed on save")
            : L.T("language.fixOnSave.off", "Linter problems are not fixed on save");
    }

    private async Task FixAllActiveAsync()
    {
        if (ActiveFile() is { } active && await FixAllAsync(active.Document, FeatureTimeout) is var result)
        {
            StatusText.Text = result switch
            {
                null => L.T("language.fixAll.unavailable", "No linter works with this file: the project has no config of ESLint or Biome, or the plugin is off"),
                < 0 => StatusText.Text, // the reason is there
                0 => L.T("language.fixAll.nothing", "Nothing to fix automatically"),
                _ => L.T("language.fixAll.done", "Fixed what the linter can fix by itself"),
            };
        }
    }

    /// <summary>The linters' fixes; null when there is no linter, -1 when it failed (the reason is in the status bar).</summary>
    private async Task<int?> FixAllAsync(EditorDocument document, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            return await _editorService.AskAsync(async f => (object?)await f.FixAllAsync(document, cts.Token)) as int?;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = L.T("language.fixAll.timeout", "The linter did not answer in time, nothing was fixed");
            return -1;
        }
        catch (LanguageFeatureException ex)
        {
            StatusText.Text = L.T("language.fixAll.error", "The linter could not fix the file: {0}", ex.Message);
            return -1;
        }
    }

    private async Task FormatActiveAsync()
    {
        if (ActiveFile() is not { } active)
        {
            return;
        }

        var selection = Editor.SelectionLength > 0 ? (Editor.SelectionStart, Editor.SelectionStart + Editor.SelectionLength) : ((int, int)?)null;
        var result = await FormatAsync(active.Tab, active.Document, selection, FeatureTimeout);
        StatusText.Text = result switch
        {
            null => L.T("language.format.unavailable", "Formatting is unavailable: {0}", NoServer),
            0 => L.T("language.format.nothing", "Nothing to format: the code is already fine"),
            _ => L.T("language.format.done", "Formatted: {0} changes", result),
        };
    }

    /// <summary>Formats a tab's document; null when no provider can, otherwise the number of changes.</summary>
    private async Task<int?> FormatAsync(EditorTab tab, EditorDocument document, (int, int)? range, TimeSpan timeout)
    {
        if (tab.Document is not { } textDocument)
        {
            return null;
        }

        using var cts = new CancellationTokenSource(timeout);
        var options = new FormattingOptions(tab.Indent.Size, !tab.Indent.UseTabs);
        var version = document.Version;
        IReadOnlyList<FileTextEdit>? edits;
        try
        {
            edits = await _editorService.AskAsync(f => f.FormatAsync(document, range, options, cts.Token));
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = L.T("language.format.timeout", "Formatting did not finish: the server did not answer in time");
            return 0;
        }
        catch (LanguageFeatureException ex)
        {
            StatusText.Text = L.T("language.format.error", "Formatting: {0}", ex.Message);
            return 0;
        }

        if (edits is null)
        {
            return null;
        }

        if (document.Version != version)
        {
            return 0; // typed meanwhile: the edits are for the old text
        }

        return ApplyEdits(textDocument, edits);
    }

    /// <summary>Format on save (if turned on): quietly, with a short timeout, before the file is written.</summary>
    private async Task FormatBeforeSaveAsync(EditorTab tab)
    {
        // The fixes first: the formatter then tidies up after them.
        if (_settings.FixOnSave && tab.EditorDocument is { } fixing && !tab.IsLarge)
        {
            await FixAllAsync(fixing, FormatOnSaveTimeout);
        }

        if (_settings.FormatOnSave && tab.EditorDocument is { } document && !tab.IsLarge)
        {
            await FormatAsync(tab, document, null, FormatOnSaveTimeout);
        }
    }

    // ---------- Rename ----------

    private async Task RenameAtCaretAsync()
    {
        if (ActiveFile() is not { } active)
        {
            return;
        }

        var document = active.Document;
        var offset = Editor.CaretOffset;
        RenameTarget? target;
        try
        {
            using var cts = new CancellationTokenSource(RenameTimeout);
            target = await _editorService.AskAsync(f => f.PrepareRenameAsync(document, offset, cts.Token));
        }
        catch (LanguageFeatureException ex)
        {
            StatusText.Text = L.T("language.rename.cannot", "Cannot rename: {0}", ex.Message);
            return;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = L.T("language.serverTimeout", "The server did not answer in time");
            return;
        }

        if (target is null)
        {
            StatusText.Text = L.T("language.rename.unavailable", "Rename is unavailable: {0}", NoServer);
            return;
        }

        var newName = await new InputDialog(L.T("language.rename.title", "Rename"), L.T("language.rename.prompt", "New name for “{0}”:", target.Placeholder), target.Placeholder, L.T("language.rename.button", "Rename"))
            .ShowDialog<string?>(this);
        Editor.Focus();
        if (string.IsNullOrWhiteSpace(newName) || newName == target.Placeholder)
        {
            return;
        }

        WorkspaceEdit? edit;
        try
        {
            using var cts = new CancellationTokenSource(RenameTimeout);
            edit = await _editorService.AskAsync(f => f.RenameAsync(document, offset, newName.Trim(), cts.Token));
        }
        catch (LanguageFeatureException ex)
        {
            StatusText.Text = L.T("language.rename.failed", "Rename failed: {0}", ex.Message);
            return;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = L.T("language.serverTimeout", "The server did not answer in time");
            return;
        }

        if (edit is not { Edits.Count: > 0 })
        {
            StatusText.Text = L.T("language.rename.nothing", "The server found nothing to rename");
            return;
        }

        var files = await ApplyWorkspaceEditAsync(edit);
        StatusText.Text = L.T("language.rename.done", "“{0}” → “{1}”: {2} edits, {3} files", target.Placeholder, newName.Trim(), edit.Edits.Count, files)
                          + (files > 1 || TabForPath(edit.Files[0]) is { IsDirty: true } ? L.T("language.rename.unsaved", " · not saved (Ctrl+Alt+S — save all)") : "");
    }

    // ---------- References, implementations ----------

    private async Task FindAtCaretAsync(NavigationKind kind)
    {
        if (ActiveFile() is not { } active)
        {
            return;
        }

        var document = active.Document;
        var offset = Editor.CaretOffset;
        var name = WordAt(Editor.Document, offset, document.LanguageId);
        var what = kind switch
        {
            NavigationKind.References => L.T("language.references", "References"),
            NavigationKind.Implementation => L.T("language.implementations", "Implementations"),
            _ => L.T("language.typeDefinition", "Type definition"),
        };

        StatusText.Text = L.T("language.nav.searching", "{0}: searching…", what);
        IReadOnlyList<SourceLocation>? locations;
        try
        {
            using var cts = new CancellationTokenSource(FeatureTimeout);
            locations = await _editorService.AskAsync(f => f.FindAsync(kind, document, offset, cts.Token));
        }
        catch (Exception ex) when (ex is LanguageFeatureException or OperationCanceledException)
        {
            StatusText.Text = ex is OperationCanceledException ? L.T("language.serverTimeout", "The server did not answer in time") : ex.Message;
            return;
        }

        if (locations is null)
        {
            StatusText.Text = L.T("language.nav.unavailable", "{0} are unavailable: {1}", what, NoServer);
            return;
        }

        // The server's own range of the symbol under the caret names it exactly ("Get-LargeFiles", "$x", "@media").
        if (NameAtCaret(locations, document, offset) is { Length: > 0 } exact)
        {
            name = exact;
        }

        if (locations.Count == 0)
        {
            StatusText.Text = L.T("language.nav.nothing", "{0}{1}: nothing found", what, (name.Length > 0 ? $" «{name}»" : ""));
            return;
        }

        if (kind != NavigationKind.References && locations.Count == 1)
        {
            StatusText.Text = "";
            await NavigateToAsync(locations[0]);
            return;
        }

        await ShowLocationsAsync($"{what}{(name.Length > 0 ? $" «{name}»" : "")}", locations);
    }

    /// <summary>Shows places in the search panel, grouped by file (click → go there).</summary>
    private async Task ShowLocationsAsync(string title, IReadOnlyList<SourceLocation> locations)
    {
        var openTexts = OnePerFile(_tabs.Where(t => t is { Kind: TabKind.File, FilePath: not null, Document: not null }))
            .ToDictionary(t => t.FilePath!, t => t.Document!.Text, StringComparer.OrdinalIgnoreCase);

        var matches = await Task.Run(() =>
        {
            var result = new List<SearchMatch>();
            foreach (var group in locations.GroupBy(l => l.FilePath, StringComparer.OrdinalIgnoreCase))
            {
                string[] lines;
                try
                {
                    var text = openTexts.TryGetValue(group.Key, out var open) ? open : File.ReadAllText(group.Key);
                    lines = text.Split('\n');
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (var location in group.OrderBy(l => l.StartLine).ThenBy(l => l.StartCharacter))
                {
                    if (location.StartLine >= lines.Length)
                    {
                        continue;
                    }

                    var line = lines[location.StartLine].TrimEnd('\r');
                    var column = Math.Min(location.StartCharacter, line.Length);
                    var length = location.EndLine == location.StartLine
                        ? Math.Clamp(location.EndCharacter - column, 0, line.Length - column)
                        : line.Length - column;
                    result.Add(new SearchMatch(group.Key, location.StartLine + 1, column + 1, length, line));
                }
            }

            return result;
        });

        ShowSidePanel(SidePanel.Search);
        _searchCts?.Cancel();
        _lastSearch = null;
        _searchRows.Clear();
        var root = _tree.RootPath ?? Path.GetDirectoryName(matches.FirstOrDefault()?.FilePath) ?? "";
        foreach (var group in matches.GroupBy(m => m.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            var list = group.ToList();
            _searchRows.Add(SearchResultRow.ForFile(group.Key, root, list.Count));
            foreach (var match in list)
            {
                _searchRows.Add(SearchResultRow.ForMatch(match));
            }
        }

        var fileCount = matches.Select(m => m.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        SearchStatus.Text = L.T("language.nav.results", "{0}: {1} · files: {2}", title, matches.Count, fileCount);
        StatusText.Text = SearchStatus.Text;
    }

    /// <summary>The text of the found place that contains the caret (references include the symbol itself), or null.</summary>
    private static string? NameAtCaret(IReadOnlyList<SourceLocation> locations, IEditorDocument document, int offset)
    {
        var (line, character) = document.GetPosition(offset);
        foreach (var l in locations)
        {
            if (string.Equals(l.FilePath, document.FilePath, StringComparison.OrdinalIgnoreCase) && l.StartLine == line
                && l.EndLine == line && l.StartCharacter <= character && character <= l.EndCharacter && l.EndCharacter > l.StartCharacter)
            {
                var start = document.GetOffset(l.StartLine, l.StartCharacter);
                var end = document.GetOffset(l.EndLine, l.EndCharacter);
                return end > start && end - start <= 200 ? document.GetText(start, end - start) : null;
            }
        }

        return null;
    }

    /// <summary>Languages whose names may contain "-" (Get-ChildItem, background-color, my-element).</summary>
    private static readonly HashSet<string> DashedNameLanguages = new(StringComparer.Ordinal)
    {
        "powershell", "css", "scss", "less", "html", "xml", "xsl", "yaml",
    };

    private static string WordAt(TextDocument document, int offset, string? languageId = null)
    {
        var dash = languageId is not null && DashedNameLanguages.Contains(languageId);
        var start = Math.Clamp(offset, 0, document.TextLength);
        var end = start;
        while (start > 0 && IsWordChar(document.GetCharAt(start - 1)))
        {
            start--;
        }

        while (end < document.TextLength && IsWordChar(document.GetCharAt(end)))
        {
            end++;
        }

        return document.GetText(start, end - start).Trim('-');

        bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' || (dash && c == '-');
    }

    // ---------- Caret idle: highlights and quick fixes ----------

    private void ClearSymbolHighlights()
    {
        if (_symbolHighlights.Matches.Count > 0)
        {
            _symbolHighlights.Matches.Clear();
            Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        }
    }

    private async Task OnCaretIdleAsync()
    {
        if (ActiveFile(quiet: true) is not { } active || !Editor.IsVisible || active.Tab.IsLarge)
        {
            return;
        }

        _caretRequest?.Cancel();
        var cts = new CancellationTokenSource(FeatureTimeout);
        _caretRequest = cts;
        var document = active.Document;
        var version = document.Version;
        var offset = Editor.CaretOffset;
        var selectionStart = Editor.SelectionLength > 0 ? Editor.SelectionStart : offset;
        var selectionEnd = Editor.SelectionLength > 0 ? Editor.SelectionStart + Editor.SelectionLength : offset;

        bool Stale() => cts.IsCancellationRequested || !ReferenceEquals(_active?.EditorDocument, document)
                                                      || document.Version != version || Editor.CaretOffset != offset;

        try
        {
            if (Editor.SelectionLength == 0)
            {
                var highlights = await _editorService.AskAsync(f => f.GetHighlightsAsync(document, offset, cts.Token));
                if (Stale())
                {
                    return;
                }

                _symbolHighlights.Matches.Clear();
                if (highlights is { Count: > 1 })
                {
                    foreach (var h in highlights.OrderBy(h => h.StartOffset))
                    {
                        _symbolHighlights.Matches.Add((h.StartOffset, Math.Max(0, h.EndOffset - h.StartOffset)));
                    }
                }

                Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
            }

            var found = await AskWithProviderAsync(f => f.GetCodeActionsAsync(document, selectionStart, selectionEnd, cts.Token));
            if (Stale())
            {
                return;
            }

            if (found is { } hit && hit.Result.Any(a => a.Disabled is null))
            {
                _codeActions = (document, version, offset, hit.Provider, hit.Result);
                PositionBulb();
            }
            else
            {
                HideBulb();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or LanguageFeatureException)
        {
            // Nothing to show here.
        }
    }

    /// <summary>Like <see cref="EditorService.AskAsync"/>, also telling which provider answered.</summary>
    private async Task<(ILanguageFeatures Provider, T Result)?> AskWithProviderAsync<T>(Func<ILanguageFeatures, Task<T?>> ask) where T : class
    {
        foreach (var provider in _editorService.LanguageFeatures.ToArray())
        {
            try
            {
                if (await ask(provider) is { } result)
                {
                    return (provider, result);
                }
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or LanguageFeatureException))
            {
                _editorService.ReportError(ex);
            }
        }

        return null;
    }

    private void HideBulb()
    {
        _codeActions = null;
        _bulb.IsVisible = false;
    }

    /// <summary>The light bulb sits in the gutter, on the caret's line.</summary>
    private void PositionBulb()
    {
        if (_codeActions is null || !Editor.IsVisible)
        {
            _bulb.IsVisible = false;
            return;
        }

        var textView = Editor.TextArea.TextView;
        var line = Editor.Document.GetLineByOffset(Math.Min(_codeActions.Value.Offset, Editor.Document.TextLength)).LineNumber;
        var y = textView.GetVisualTopByDocumentLine(line) - textView.ScrollOffset.Y;
        if (y < 0 || y > textView.Bounds.Height - 4 || textView.TranslatePoint(new Point(0, y), EditorOverlay) is not { } origin)
        {
            _bulb.IsVisible = false;
            return;
        }

        Canvas.SetLeft(_bulb, 0); // the far left of the gutter: the folding chevrons are right before the code
        Canvas.SetTop(_bulb, origin.Y + (textView.DefaultLineHeight - _bulb.Height) / 2);
        _bulb.IsVisible = true;
    }

    private async Task ShowCodeActionsAsync()
    {
        if (ActiveFile() is not { } active)
        {
            return;
        }

        var document = active.Document;
        var offset = Editor.CaretOffset;
        ILanguageFeatures provider;
        IReadOnlyList<CodeActionInfo> actions;
        if (_codeActions is { } cached && ReferenceEquals(cached.Document, document) && cached.Version == document.Version
            && cached.Offset == offset && Editor.SelectionLength == 0)
        {
            (provider, actions) = (cached.Provider, cached.Actions);
        }
        else
        {
            var start = Editor.SelectionLength > 0 ? Editor.SelectionStart : offset;
            var end = Editor.SelectionLength > 0 ? Editor.SelectionStart + Editor.SelectionLength : offset;
            using var cts = new CancellationTokenSource(FeatureTimeout);
            try
            {
                if (await AskWithProviderAsync(f => f.GetCodeActionsAsync(document, start, end, cts.Token)) is not { } found)
                {
                    StatusText.Text = L.T("language.quickFixes.unavailable", "Quick fixes are unavailable: {0}", NoServer);
                    return;
                }

                (provider, actions) = found;
            }
            catch (Exception ex) when (ex is OperationCanceledException or LanguageFeatureException)
            {
                StatusText.Text = ex is OperationCanceledException ? L.T("language.serverTimeout", "The server did not answer in time") : ex.Message;
                return;
            }
        }

        var available = actions
            .Where(a => a.Disabled is null)
            .OrderByDescending(a => a.IsPreferred)
            .ThenByDescending(a => a.IsQuickFix)
            .ToList();
        if (available.Count == 0)
        {
            StatusText.Text = L.T("language.quickFixes.none", "No quick fixes here");
            return;
        }

        var items = available
            .Select(a => new PaletteItem(a.Title, ActionKindLabel(a.Kind), a.IsPreferred ? "★" : null,
                a.IsQuickFix ? QuickFixIcon : CommandIcon, () => _ = RunCodeActionAsync(provider, a)))
            .ToList();
        OpenPaletteList(items, L.T("language.quickFixes.title", "Quick Fixes and Refactoring · ↑↓ Enter Esc"));
    }

    private static readonly IBrush QuickFixIcon = new SolidColorBrush(Color.Parse("#E5B045"));

    private static string ActionKindLabel(string? kind) => kind switch
    {
        null or "" => "",
        _ when kind.StartsWith("quickfix", StringComparison.Ordinal) => L.T("language.action.quickfix", "fix"),
        _ when kind.StartsWith("refactor", StringComparison.Ordinal) => L.T("language.action.refactor", "refactoring"),
        _ when kind.StartsWith("source", StringComparison.Ordinal) => L.T("language.action.source", "whole file"),
        _ => kind,
    };

    private async Task RunCodeActionAsync(ILanguageFeatures provider, CodeActionInfo action)
    {
        HideBulb();
        try
        {
            using var cts = new CancellationTokenSource(RenameTimeout);
            var error = await provider.RunCodeActionAsync(action, cts.Token);
            StatusText.Text = error ?? L.T("language.action.done", "Done: {0}", action.Title);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = L.T("language.serverTimeout", "The server did not answer in time");
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("language.action.failed", "Failed: {0}", ex.Message);
        }

        Editor.Focus();
    }

    // ---------- Document info: folding, symbols, breadcrumbs ----------

    /// <summary>A tab became active: its folding, symbols and breadcrumbs.</summary>
    private void OnLanguageTabActivated(EditorTab? tab)
    {
        HideBulb();
        ClearSymbolHighlights();
        InstallFolding(tab);
        ShowGutterOf(tab);
        _breadcrumbKey = "";
        UpdateBreadcrumbs();
        _documentIdle.Stop();
        ShowSemantics();
        ShowInlayHints();
        if (tab is { Kind: TabKind.File })
        {
            _ = RefreshDocumentInfoAsync();
        }
    }

    private async Task RefreshDocumentInfoAsync()
    {
        if (ActiveFile(quiet: true) is not { } active || active.Tab.Document is not { } textDocument)
        {
            return;
        }

        _documentRequest?.Cancel();
        var cts = new CancellationTokenSource(FeatureTimeout);
        _documentRequest = cts;
        var (tab, document) = active;
        var version = document.Version;
        bool Stale() => cts.IsCancellationRequested || !ReferenceEquals(_active, tab) || document.Version != version;

        try
        {
            if (_folding is not null && ReferenceEquals(_foldingTab, tab))
            {
                var ranges = await _editorService.AskAsync(f => f.GetFoldingRangesAsync(document, cts.Token));
                if (ranges is null)
                {
                    var text = textDocument.Text;
                    var tabSize = tab.Indent.Size;
                    ranges = await Task.Run(() => IndentFolding.Compute(text, tabSize), cts.Token);
                }

                if (Stale())
                {
                    return;
                }

                ApplyFoldings(tab, textDocument, ranges);
            }

            var symbols = await _editorService.AskAsync(f => f.GetDocumentSymbolsAsync(document, cts.Token));
            if (Stale())
            {
                return;
            }

            _symbols = (document, version, symbols ?? Array.Empty<DocumentSymbolInfo>());
            UpdateBreadcrumbs();
        }
        catch (Exception ex) when (ex is OperationCanceledException or LanguageFeatureException)
        {
            // Try again after the next edit.
        }
    }

    private IReadOnlyList<DocumentSymbolInfo>? ActiveSymbols() =>
        _symbols is { } s && ReferenceEquals(s.Document, _active?.EditorDocument) ? s.Symbols : null;

    private void UpdateBreadcrumbs()
    {
        if (_active is not { Kind: TabKind.File, FilePath: { } path } || !Editor.IsVisible && _active.Pane is null)
        {
            Breadcrumbs.IsVisible = false;
            _breadcrumbKey = "";
            return;
        }

        var parts = new List<(string Text, Action? Click)>();
        var root = _tree.RootPath;
        var relative = root is not null && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? Path.GetRelativePath(root, path)
            : Path.GetFileName(path);
        foreach (var piece in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            parts.Add((piece, null));
        }

        parts[^1] = (parts[^1].Text, () => OpenPalette(SymbolPrefix));

        if (ActiveSymbols() is { Count: > 0 } symbols)
        {
            var location = Editor.Document.GetLocation(Math.Min(Editor.CaretOffset, Editor.Document.TextLength));
            foreach (var symbol in SymbolOutline.PathAt(symbols, location.Line - 1, location.Column - 1))
            {
                var s = symbol;
                parts.Add((symbol.Name, () => GoToSymbol(s)));
            }
        }

        var key = path + "|" + string.Join("›", parts.Select(p => p.Text));
        Breadcrumbs.IsVisible = true;
        if (key == _breadcrumbKey)
        {
            return;
        }

        _breadcrumbKey = key;
        Breadcrumbs.Children.Clear();
        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                Breadcrumbs.Children.Add(new TextBlock { Text = "›", Classes = { "caption" }, Margin = new Thickness(6, 0) });
            }

            var (text, click) = parts[i];
            var crumb = new TextBlock { Text = text, Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center };
            if (i == parts.Count - 1)
            {
                crumb.Classes.Remove("caption");
            }

            if (click is not null)
            {
                crumb.Cursor = new Cursor(StandardCursorType.Hand);
                crumb.PointerPressed += (_, e) =>
                {
                    e.Handled = true;
                    click();
                };
            }

            Breadcrumbs.Children.Add(crumb);
        }
    }

    private void GoToSymbol(DocumentSymbolInfo symbol)
    {
        if (_active?.FilePath is { } path)
        {
            _ = NavigateToAsync(new SourceLocation(path, symbol.NameLine, symbol.NameCharacter, symbol.NameLine,
                symbol.NameCharacter + symbol.Name.Length));
        }
    }

    // ---------- Folding ----------

    /// <summary>
    /// Removes folding from the editor, remembering what was folded. Must run BEFORE the editor gets
    /// another document: the folding manager belongs to the old one, and AvaloniaEdit throws
    /// "Invalid document" when it builds lines of the new document with it.
    /// </summary>
    private void UninstallFolding()
    {
        if (_folding is null)
        {
            return;
        }

        if (_foldingTab is not null)
        {
            _foldingTab.FoldedStarts = _folding.AllFoldings.Where(f => f.IsFolded).Select(f => f.StartOffset).ToHashSet();
        }

        if (_foldingMargin is not null)
        {
            _foldingMargin.Manager = null; // the margin stays as a gap (see ChevronFoldingMargin)
        }

        FoldingManager.Uninstall(_folding);
        _folding = null;
        _foldingTab = null;
    }

    private ChevronFoldingMargin? _foldingMargin { get => _view.FoldingMargin; set => _view.FoldingMargin = value; }

    /// <summary>
    /// Drops AvaloniaEdit's folding margin (boxes and tree lines) that <see cref="FoldingManager.Install"/>
    /// adds, and gives the folding to our chevron gutter. The gutter is added once and stays, also for tabs
    /// without folding: when it was removed together with a document change, AvaloniaEdit kept the old
    /// gutter layout and the line numbers of a large file ran into the code.
    /// </summary>
    private void ReplaceFoldingMargin(FoldingManager manager)
    {
        var margins = Editor.TextArea.LeftMargins;
        if (margins.OfType<FoldingMargin>().FirstOrDefault() is { } standard)
        {
            margins.Remove(standard);
        }

        EnsureFoldingMargin().Manager = manager;
    }

    private ChevronFoldingMargin EnsureFoldingMargin()
    {
        if (_foldingMargin is null)
        {
            _foldingMargin = new ChevronFoldingMargin { ShowOpen = Editor.IsPointerOver };
            Editor.TextArea.LeftMargins.Add(_foldingMargin);
            StyleFoldingMargin();
        }

        return _foldingMargin;
    }

    private void InstallFolding(EditorTab? tab)
    {
        UninstallFolding();
        EnsureFoldingMargin(); // the same gutter for every tab, also without folding

        if (tab is not { Kind: TabKind.File, IsLarge: false, Document: { } document })
        {
            return;
        }

        _folding = FoldingManager.Install(Editor.TextArea);
        _foldingTab = tab;
        ReplaceFoldingMargin(_folding);
        StyleFoldingMargin();
        if (tab.Foldings is { } saved)
        {
            var valid = saved.Where(f => f.EndOffset <= document.TextLength && f.StartOffset < f.EndOffset).ToList();
            _folding.UpdateFoldings(valid, -1);
            RestoreFolded(tab);
        }
    }

    private void ApplyFoldings(EditorTab tab, TextDocument document, IReadOnlyList<FoldingRangeInfo> ranges)
    {
        if (_folding is null)
        {
            return;
        }

        var lineCount = document.LineCount;
        var list = ranges
            .Where(r => r.EndLine > r.StartLine && r.StartLine >= 0 && r.StartLine < lineCount)
            .Select(r =>
            {
                var start = document.GetLineByNumber(r.StartLine + 1);
                var end = document.GetLineByNumber(Math.Min(r.EndLine + 1, lineCount));
                return new NewFolding(start.EndOffset, end.EndOffset) { Name = "…" };
            })
            .Where(f => f.EndOffset > f.StartOffset)
            .GroupBy(f => (f.StartOffset, f.EndOffset)).Select(g => g.First())
            .OrderBy(f => f.StartOffset)
            .ToList();

        var firstUpdate = tab.Foldings is null;
        _folding.UpdateFoldings(list, -1);
        tab.Foldings = list;
        if (firstUpdate)
        {
            RestoreFolded(tab);
        }
    }

    private void RestoreFolded(EditorTab tab)
    {
        if (_folding is null || tab.FoldedStarts is not { Count: > 0 } folded)
        {
            return;
        }

        foreach (var section in _folding.AllFoldings)
        {
            if (folded.Contains(section.StartOffset))
            {
                section.IsFolded = true;
            }
        }
    }

    private void StyleFoldingMargin()
    {
        if (_palette is not { } p)
        {
            return;
        }

        if (_foldingMargin is { } margin)
        {
            margin.Brush = new SolidColorBrush(p.TextMuted);
            margin.HoverBrush = new SolidColorBrush(p.Text);
            margin.InvalidateVisual();
        }

        // The "…" of a folded block, in the theme's muted text color.
        FoldingElementGenerator.TextBrush = new SolidColorBrush(p.TextMuted);
    }

    /// <summary>Folds (or unfolds) the innermost block at the caret: the one starting on its line, or around it.</summary>
    private void FoldAtCaret(bool fold)
    {
        if (_folding is null || ActiveFile(quiet: true) is null)
        {
            return;
        }

        var offset = Editor.CaretOffset;
        var lineEnd = Editor.Document.GetLineByOffset(offset).EndOffset;
        var candidates = _folding.GetFoldingsAt(lineEnd)
            .Concat(_folding.GetFoldingsContaining(offset))
            .Where(f => f.IsFolded != fold)
            .OrderByDescending(f => f.StartOffset)
            .ToList();
        if (candidates.FirstOrDefault() is { } section)
        {
            section.IsFolded = fold;
        }
    }

    private void FoldAll(bool fold)
    {
        if (_folding is null)
        {
            return;
        }

        foreach (var section in _folding.AllFoldings)
        {
            section.IsFolded = fold;
        }
    }
}
