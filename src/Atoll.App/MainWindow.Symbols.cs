using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using Atoll.App.Palette;
using Atoll.Core.Editing;
using Atoll.Core.Search;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>Palette modes: "@" symbols of the file, "#" symbols of the project, ":" go to a line.</summary>
public partial class MainWindow
{
    private const int MaxSymbolResults = 200;

    private CancellationTokenSource? _workspaceSymbolsCts;
    private (string Query, List<PaletteItem> Items)? _workspaceSymbolResults;
    private bool _symbolsLoading;

    // ---------- "@" ----------

    private void FillDocumentSymbols(string query)
    {
        if (ActiveFile(quiet: true) is not { } active)
        {
            PaletteHint.Text = L.T("symbols.needFile", "Symbols are available for an open code file");
            return;
        }

        // An empty list may be from before the server started: ask again.
        if (ActiveSymbols() is not { Count: > 0 } symbols || _symbols?.Version != active.Document.Version)
        {
            PaletteHint.Text = L.T("symbols.loading", "Loading symbols…");
            if (!_symbolsLoading)
            {
                _ = LoadSymbolsForPaletteAsync(active.Document);
            }

            if (ActiveSymbols() is not { Count: > 0 } cached)
            {
                return;
            }

            symbols = cached;
        }

        if (symbols.Count == 0)
        {
            PaletteHint.Text = L.T("symbols.none", "No symbols: {0}", NoServer);
            return;
        }

        var flat = SymbolOutline.Flatten(symbols);
        IEnumerable<(DocumentSymbolInfo Symbol, int Depth)> shown = query.Length == 0
            ? flat
            : flat
                .Select(x => (x, score: FuzzyMatcher.Score(query, x.Symbol.Name)))
                .Where(x => x.score is not null)
                .OrderByDescending(x => x.score)
                .Select(x => (x.x.Symbol, 0));

        foreach (var (symbol, depth) in shown.Take(MaxSymbolResults))
        {
            var s = symbol;
            _paletteItems.Add(new PaletteItem(new string(' ', depth * 3) + symbol.Name,
                SymbolKindLabel(symbol.Kind) + (string.IsNullOrWhiteSpace(symbol.Detail) ? "" : " · " + FirstLine(symbol.Detail)),
                (symbol.NameLine + 1).ToString(), SymbolBrush(symbol.Kind), () => GoToSymbol(s)));
        }

        PaletteHint.Text = L.T("symbols.fileCount", "File symbols: {0} · ↑↓ Enter Esc", flat.Count);
    }

    private async Task LoadSymbolsForPaletteAsync(IEditorDocument document)
    {
        _symbolsLoading = true;
        try
        {
            using var cts = new CancellationTokenSource(FeatureTimeout);
            var version = document.Version;
            var symbols = await _editorService.AskAsync(f => f.GetDocumentSymbolsAsync(document, cts.Token));
            if (document.Version == version)
            {
                _symbols = (document, version, symbols ?? Array.Empty<DocumentSymbolInfo>());
            }

            if (symbols is not { Count: > 0 } && PaletteLayer.IsVisible && (PaletteInput.Text ?? "").StartsWith(SymbolPrefix))
            {
                PaletteHint.Text = symbols is null ? L.T("symbols.none", "No symbols: {0}", NoServer) : L.T("symbols.emptyFile", "The file has no symbols");
                return;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or LanguageFeatureException)
        {
            _symbols = (document, document.Version, Array.Empty<DocumentSymbolInfo>());
        }
        finally
        {
            _symbolsLoading = false;
        }

        if (PaletteLayer.IsVisible && (PaletteInput.Text ?? "").StartsWith(SymbolPrefix))
        {
            RefreshPalette();
        }
    }

    // ---------- "#" ----------

    private void FillWorkspaceSymbols(string query)
    {
        if (query.Length == 0)
        {
            PaletteHint.Text = L.T("symbols.projectHint", "Type the name of a class, function or variable · symbols are found by the language servers of open files");
            return;
        }

        if (_workspaceSymbolResults is { } ready && ready.Query == query)
        {
            foreach (var item in ready.Items)
            {
                _paletteItems.Add(item);
            }

            PaletteHint.Text = ready.Items.Count == 0
                ? L.T("symbols.nothingFound", "Nothing found")
                : L.T("symbols.found", "Found: {0}{1} · ↑↓ Enter Esc", ready.Items.Count, (ready.Items.Count == MaxSymbolResults ? "+" : ""));
            return;
        }

        PaletteHint.Text = L.T("symbols.searching", "Searching…");
        _ = SearchWorkspaceSymbolsAsync(query);
    }

    private async Task SearchWorkspaceSymbolsAsync(string query)
    {
        _workspaceSymbolsCts?.Cancel();
        var cts = new CancellationTokenSource(FeatureTimeout);
        _workspaceSymbolsCts = cts;
        try
        {
            await Task.Delay(150, cts.Token); // wait for the next key
            var results = await _editorService.AskAsync(f => f.GetWorkspaceSymbolsAsync(query, cts.Token));
            if (cts.IsCancellationRequested)
            {
                return;
            }

            var root = _tree.RootPath;
            var items = (results ?? Array.Empty<WorkspaceSymbolInfo>())
                .Select(s => (s, score: FuzzyMatcher.Score(query, s.Name) ?? int.MinValue))
                .OrderByDescending(x => x.score)
                .Take(MaxSymbolResults)
                .Select(x =>
                {
                    var s = x.s;
                    var file = root is not null && s.FilePath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                        ? Path.GetRelativePath(root, s.FilePath)
                        : Path.GetFileName(s.FilePath);
                    var detail = $"{SymbolKindLabel(s.Kind)}{(string.IsNullOrEmpty(s.Container) ? "" : " · " + s.Container)} · {file}";
                    return new PaletteItem(s.Name, detail, (s.Line + 1).ToString(), SymbolBrush(s.Kind),
                        () => _ = NavigateToAsync(new SourceLocation(s.FilePath, s.Line, s.Character, s.Line, s.Character + s.Name.Length)));
                })
                .ToList();

            _workspaceSymbolResults = (query, items);
            if (results is null)
            {
                _workspaceSymbolResults = (query, new List<PaletteItem>());
            }

            if (PaletteLayer.IsVisible && (PaletteInput.Text ?? "").StartsWith(WorkspaceSymbolPrefix)
                && (PaletteInput.Text ?? "")[WorkspaceSymbolPrefix.Length..].Trim() == query)
            {
                RefreshPalette();
                if (results is null)
                {
                    PaletteHint.Text = L.T("symbols.projectUnavailable", "Symbol search is unavailable: {0}", NoServer);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or LanguageFeatureException)
        {
            // A newer query replaced this one.
        }
    }

    // ---------- ":" ----------

    private void FillGoToLine(string query)
    {
        if (ActiveFile(quiet: true) is null)
        {
            PaletteHint.Text = L.T("symbols.openFile", "Open a file");
            return;
        }

        var document = Editor.Document;
        var parts = query.Split(':', ',');
        if (query.Length == 0 || !int.TryParse(parts[0], out var line))
        {
            PaletteHint.Text = L.T("symbols.lineHint", "Line number (1–{0}), or “line:column”", document.LineCount);
            return;
        }

        var column = parts.Length > 1 && int.TryParse(parts[1], out var c) ? Math.Max(1, c) : 1;
        line = Math.Clamp(line, 1, document.LineCount);
        _paletteItems.Add(new PaletteItem(L.T("symbols.goToLine", "Go to line {0}", line) + (column > 1 ? L.T("symbols.goToColumn", ", column {0}", column) : ""), null, null, CommandIcon,
            () =>
            {
                var target = document.GetLineByNumber(line);
                Editor.CaretOffset = target.Offset + Math.Min(column - 1, target.Length);
                Editor.ScrollTo(line, column, AvaloniaEdit.Rendering.VisualYPosition.LineMiddle,
                    Editor.TextArea.TextView.Bounds.Height / 2, 0.3);
                Editor.Focus();
            }));
        PaletteHint.Text = L.T("symbols.goHint", "Enter — go · Esc");
    }

    // ---------- Look ----------

    private static string FirstLine(string text)
    {
        var line = text.Split('\n')[0].Trim();
        return line.Length > 80 ? line[..80] + "…" : line;
    }

    private static string SymbolKindLabel(SymbolKind kind) => kind switch
    {
        SymbolKind.File => L.T("symbol.file", "file"),
        SymbolKind.Module or SymbolKind.Package => L.T("symbol.module", "module"),
        SymbolKind.Namespace => L.T("symbol.namespace", "namespace"),
        SymbolKind.Class => L.T("symbol.class", "class"),
        SymbolKind.Method => L.T("symbol.method", "method"),
        SymbolKind.Property => L.T("symbol.property", "property"),
        SymbolKind.Field => L.T("symbol.field", "field"),
        SymbolKind.Constructor => L.T("symbol.constructor", "constructor"),
        SymbolKind.Enum => L.T("symbol.enum", "enum"),
        SymbolKind.Interface => L.T("symbol.interface", "interface"),
        SymbolKind.Function => L.T("symbol.function", "function"),
        SymbolKind.Variable => L.T("symbol.variable", "variable"),
        SymbolKind.Constant => L.T("symbol.constant", "constant"),
        SymbolKind.EnumMember => L.T("symbol.value", "value"),
        SymbolKind.Struct => L.T("symbol.struct", "struct"),
        SymbolKind.Event => L.T("symbol.event", "event"),
        SymbolKind.Operator => L.T("symbol.operator", "operator"),
        SymbolKind.TypeParameter => L.T("symbol.typeParameter", "type parameter"),
        SymbolKind.Key => L.T("symbol.key", "key"),
        SymbolKind.Object => L.T("symbol.object", "object"),
        SymbolKind.Array => L.T("symbol.array", "array"),
        _ => L.T("symbol.value", "value"),
    };

    private static readonly IBrush TypeSymbolBrush = new SolidColorBrush(Color.Parse("#4EC9B0"));
    private static readonly IBrush FunctionSymbolBrush = new SolidColorBrush(Color.Parse("#B48EF2"));
    private static readonly IBrush MemberSymbolBrush = new SolidColorBrush(Color.Parse("#6CB6FF"));

    private static IBrush SymbolBrush(SymbolKind kind) => kind switch
    {
        SymbolKind.Class or SymbolKind.Interface or SymbolKind.Struct or SymbolKind.Enum or SymbolKind.Namespace
            or SymbolKind.Module or SymbolKind.TypeParameter => TypeSymbolBrush,
        SymbolKind.Method or SymbolKind.Function or SymbolKind.Constructor or SymbolKind.Operator => FunctionSymbolBrush,
        SymbolKind.Property or SymbolKind.Field or SymbolKind.Variable or SymbolKind.Constant or SymbolKind.EnumMember
            or SymbolKind.Key => MemberSymbolBrush,
        _ => CommandIcon,
    };
}
