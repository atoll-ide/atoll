using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Atoll.App.Editor;
using Atoll.App.Palette;
using Atoll.App.Theme;
using Atoll.App.Workspace;
using Atoll.Core.Search;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Palette: Ctrl+P searches files of the open folder, Ctrl+Shift+P (or "&gt;" in the field) runs commands.
/// </summary>
public partial class MainWindow
{
    private const int MaxPaletteResults = 50;
    private const string CommandPrefix = ">";
    private const string SymbolPrefix = "@";
    private const string WorkspaceSymbolPrefix = "#";
    private const string LinePrefix = ":";

    private static readonly IBrush CommandIcon = new ImmutableSolidColorBrush(Color.Parse("#8A8F98"));

    private readonly ObservableCollection<PaletteItem> _paletteItems = new();
    private List<string> _fileIndex = new();
    private CancellationTokenSource? _indexCts;
    private bool _indexing;

    /// <summary>A ready list shown instead of files and commands (e.g. several definitions); null normally.</summary>
    private (List<PaletteItem> Items, string Hint)? _paletteList;

    private void InitPalette()
    {
        PaletteList.ItemsSource = _paletteItems;
        PaletteInput.TextChanged += (_, _) => RefreshPalette();

        // Tunnel so Up/Down/Enter/Escape reach us before the TextBox handles them.
        PaletteInput.AddHandler(KeyDownEvent, OnPaletteKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnSearchBoxClick(object? sender, RoutedEventArgs e) => OpenPalette("");

    /// <summary>Shows a ready list in the palette; typing filters it by title and detail.</summary>
    private void OpenPaletteList(List<PaletteItem> items, string hint)
    {
        _paletteList = (items, hint);
        PaletteLayer.IsVisible = true;
        PaletteInput.Text = "";
        RefreshPalette();
        PaletteInput.Focus();
    }

    private void OpenPalette(string prefix)
    {
        _paletteList = null;
        PaletteLayer.IsVisible = true;
        PaletteInput.Text = prefix;
        PaletteInput.CaretIndex = prefix.Length;
        RefreshPalette();
        PaletteInput.Focus();

        if (prefix.Length == 0)
        {
            _ = RebuildFileIndexAsync();
        }
    }

    private void ClosePalette()
    {
        PaletteLayer.IsVisible = false;
        _paletteList = null;
        if (_active is { Kind: TabKind.File })
        {
            Editor.Focus();
        }
    }

    private void OnPaletteBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        // Only clicks on the dimmed backdrop close the palette, not clicks inside it.
        if (ReferenceEquals(e.Source, PaletteLayer))
        {
            ClosePalette();
        }
    }

    private void OnPaletteItemTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PaletteItem item)
        {
            Execute(item);
        }
    }

    private void OnPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                MovePaletteSelection(+1);
                e.Handled = true;
                break;
            case Key.Up:
                MovePaletteSelection(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                if (PaletteList.SelectedItem is PaletteItem item)
                {
                    Execute(item);
                }
                e.Handled = true;
                break;
            case Key.Escape:
                ClosePalette();
                e.Handled = true;
                break;
        }
    }

    private void MovePaletteSelection(int delta)
    {
        if (_paletteItems.Count == 0)
        {
            return;
        }

        var index = Math.Clamp(PaletteList.SelectedIndex + delta, 0, _paletteItems.Count - 1);
        PaletteList.SelectedIndex = index;
        PaletteList.ScrollIntoView(index);
    }

    private void Execute(PaletteItem item)
    {
        if (item.Execute is null)
        {
            return;
        }

        ClosePalette();
        item.Execute();
    }

    // ---------- Filling the list ----------

    private void RefreshPalette()
    {
        var text = PaletteInput.Text ?? "";
        _paletteItems.Clear();

        if (_paletteList is { } list)
        {
            var query = text.Trim();
            foreach (var item in list.Items.Where(i => query.Length == 0
                                                       || i.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                                                       || i.Detail.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                _paletteItems.Add(item);
            }

            PaletteHint.Text = list.Hint;
        }
        else if (text.StartsWith(CommandPrefix))
        {
            FillCommands(text[CommandPrefix.Length..].Trim());
        }
        else if (text.StartsWith(SymbolPrefix))
        {
            FillDocumentSymbols(text[SymbolPrefix.Length..].Trim());
        }
        else if (text.StartsWith(WorkspaceSymbolPrefix))
        {
            FillWorkspaceSymbols(text[WorkspaceSymbolPrefix.Length..].Trim());
        }
        else if (text.StartsWith(LinePrefix))
        {
            FillGoToLine(text[LinePrefix.Length..].Trim());
        }
        else
        {
            FillFiles(text.Trim());
        }

        PaletteList.SelectedIndex = _paletteItems.Count > 0 ? 0 : -1;
    }

    private void FillFiles(string query)
    {
        var root = _tree.RootPath;
        if (root is null)
        {
            _paletteItems.Add(new PaletteItem(L.T("palette.noFolder", "No folder is open"), L.T("palette.noFolder.hint", "Open a folder to search files"), "Ctrl+O", CommandIcon,
                () => _ = PickFolderAsync()));
            PaletteHint.Text = L.T("palette.typeForCommands", "Type “>” to search commands");
            return;
        }

        IEnumerable<string> results;
        if (query.Length == 0)
        {
            // Empty query: open tabs first, then the beginning of the index.
            var open = _tabs.Where(t => t.FilePath is not null).Select(t => t.FilePath!);
            results = open.Concat(_fileIndex).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxPaletteResults);
        }
        else
        {
            results = _fileIndex
                .Select(path => (path, score: FuzzyMatcher.ScorePath(query, Path.GetRelativePath(root, path))))
                .Where(x => x.score is not null)
                .OrderByDescending(x => x.score)
                .ThenBy(x => x.path.Length)
                .Take(MaxPaletteResults)
                .Select(x => x.path);
        }

        foreach (var path in results)
        {
            var relativeFolder = Path.GetDirectoryName(Path.GetRelativePath(root, path)) ?? "";
            var p = path;
            _paletteItems.Add(new PaletteItem(Path.GetFileName(path), relativeFolder, null, FileIcons.For(path),
                () => _ = OpenFileAsync(p, activate: true)));
        }

        PaletteHint.Text = _indexing
            ? L.T("palette.indexing", "Indexing files…")
            : query.Length == 0
                ? L.T("palette.filesInFolder", "Files in the folder: {0:N0} · “>” — commands · ↑↓ Enter Esc", _fileIndex.Count)
                : L.T("palette.found", "Found: {0}{1} · ↑↓ Enter Esc", _paletteItems.Count, (_paletteItems.Count == MaxPaletteResults ? "+" : ""));
        if (query.Length == 0 && !_indexing)
        {
            PaletteHint.Text += L.T("palette.symbolsHint", " · “@” file symbols · “#” project symbols · “:” line");
        }
    }

    private void FillCommands(string query)
    {
        var commands = BuildCommands();
        var matches = query.Length == 0
            ? commands
            : commands
                .Select((c, i) => (c, i, score: FuzzyMatcher.Score(query, c.Title)))
                .Where(x => x.score is not null)
                .OrderByDescending(x => x.score)
                .ThenBy(x => x.i)
                .Select(x => x.c)
                .ToList();

        foreach (var command in matches)
        {
            _paletteItems.Add(command);
        }

        PaletteHint.Text = L.T("palette.commandsHint", "Commands · delete “>” to search files · ↑↓ Enter Esc");
    }

    private List<PaletteItem> BuildCommands()
    {
        PaletteItem Cmd(string title, string? shortcut, Action action) =>
            new(title, null, shortcut, CommandIcon, action);

        var list = RegisteredPaletteCommands().ToList();
        list.AddRange(LanguageCommands());

        foreach (var preset in ThemePresets.All.Concat(ThemeStore.LoadCustom()))
        {
            var p = preset;
            list.Add(Cmd(L.T("palette.theme", "Theme: {0}", p.Name), null, () => _themePanel.ApplyPreset(p)));
        }

        return list;
    }

    // ---------- File index ----------

    private async Task RebuildFileIndexAsync()
    {
        var root = _tree.RootPath;
        if (root is null)
        {
            return;
        }

        _indexCts?.Cancel();
        var cts = new CancellationTokenSource();
        _indexCts = cts;
        _indexing = true;

        try
        {
            var files = await Task.Run(() => FileIndex.Build(root, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || _tree.RootPath != root)
            {
                return;
            }

            _fileIndex = files;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_indexCts, cts))
            {
                _indexing = false;
            }
        }

        // Update the list if the user is looking at files right now.
        if (PaletteLayer.IsVisible && !(PaletteInput.Text ?? "").StartsWith(CommandPrefix))
        {
            RefreshPalette();
        }
    }
}
