using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Atoll.App.Editor;
using Atoll.App.Search;
using Atoll.App.UI;
using Atoll.Sdk.UI;
using Atoll.Core.Files;
using Atoll.Core.Search;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Search: Ctrl+Shift+F searches and replaces in the whole folder (left island, "Поиск" tab);
/// Ctrl+F / Ctrl+H use the editor's built-in search panel for the current file.
/// </summary>
public partial class MainWindow
{
    private readonly ObservableCollection<SearchResultRow> _searchRows = new();
    private DispatcherTimer _searchDebounce = null!;
    private CancellationTokenSource? _searchCts;
    private (SearchOptions Options, SearchSummary Summary)? _lastSearch;

    private void InitSearch()
    {
        SearchResults.ItemsSource = _searchRows;

        // Search while typing, but only after a short pause.
        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            _ = RunSearchAsync();
        };

        SearchQuery.TextChanged += (_, _) => ScheduleSearch();
        MatchCaseToggle.IsCheckedChanged += (_, _) => ScheduleSearch();
        WholeWordToggle.IsCheckedChanged += (_, _) => ScheduleSearch();
        RegexToggle.IsCheckedChanged += (_, _) => ScheduleSearch();
        SearchQuery.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _searchDebounce.Stop();
                _ = RunSearchAsync();
                e.Handled = true;
            }
        };
    }

    /// <summary>Opens the "Поиск" tab; the selected text in the editor becomes the query.</summary>
    private void OpenProjectSearch()
    {
        ShowSidePanel(SidePanel.Search);

        if (_active is { Kind: TabKind.File } && Editor.SelectedText is { Length: > 0 and < 200 } selected
            && !selected.Contains('\n'))
        {
            SearchQuery.Text = selected;
        }

        SearchQuery.Focus();
        SearchQuery.SelectAll();
    }

    private void OpenFileSearch(bool replace)
    {
        if (SettingsSearch is { } focusSearch)
        {
            focusSearch();
            return;
        }

        OpenFind(replace);
    }

    // ---------- Searching ----------

    private void ScheduleSearch()
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private SearchOptions CurrentSearchOptions() => new(
        SearchQuery.Text ?? "",
        MatchCase: MatchCaseToggle.IsChecked == true,
        WholeWord: WholeWordToggle.IsChecked == true,
        UseRegex: RegexToggle.IsChecked == true);

    private async Task RunSearchAsync()
    {
        _searchCts?.Cancel();
        _lastSearch = null;

        var options = CurrentSearchOptions();
        if (options.Query.Length == 0)
        {
            _searchRows.Clear();
            SearchStatus.Text = "";
            return;
        }

        var root = _tree.RootPath;
        if (root is null)
        {
            _searchRows.Clear();
            SearchStatus.Text = L.T("search.openFolderFirst", "Open a folder first (Ctrl+O)");
            return;
        }

        try
        {
            TextSearch.BuildRegex(options);
        }
        catch (ArgumentException ex)
        {
            _searchRows.Clear();
            SearchStatus.Text = L.T("search.regexError", "Error in the regular expression: {0}", ex.Message);
            return;
        }

        // Open files are searched as they are in the editor, including unsaved changes.
        var openTexts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tab in _tabs)
        {
            if (tab is { Kind: TabKind.File, FilePath: { } path, Document: { } document })
            {
                openTexts[path] = document.Text;
            }
        }

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        SearchStatus.Text = L.T("search.searching", "Searching…");

        SearchSummary summary;
        try
        {
            var files = _fileIndex.Count > 0 ? _fileIndex : null;
            summary = await Task.Run(() =>
            {
                var list = files ?? FileIndex.Build(root, cts.Token);
                return TextSearch.FindInFiles(list, options, openTexts, cancellationToken: cts.Token);
            }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (RegexMatchTimeoutException)
        {
            SearchStatus.Text = L.T("search.regexTooComplex", "The regular expression is too complex: search stopped");
            return;
        }

        if (!ReferenceEquals(_searchCts, cts))
        {
            return; // a newer search has started
        }

        _lastSearch = (options, summary);
        _searchRows.Clear();
        foreach (var group in summary.Matches.GroupBy(m => m.FilePath))
        {
            var matches = group.ToList();
            _searchRows.Add(SearchResultRow.ForFile(group.Key, root, matches.Count));
            foreach (var match in matches)
            {
                _searchRows.Add(SearchResultRow.ForMatch(match));
            }
        }

        SearchStatus.Text = summary.Matches.Count == 0
            ? L.T("search.nothingFound", "Nothing found · files searched: {0:N0}", summary.FilesSearched)
            : L.T("search.found", "Matches: {0:N0}{1} · files: {2:N0}", summary.Matches.Count, (summary.Truncated ? "+" : ""), summary.FilesWithMatches);
    }

    private void OnSearchResultTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is SearchResultRow row)
        {
            _ = OpenSearchResultAsync(row);
        }
    }

    private void OnSearchResultsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None } && SearchResults.SelectedItem is SearchResultRow row)
        {
            e.Handled = true;
            _ = OpenSearchResultAsync(row);
        }
    }

    private async Task OpenSearchResultAsync(SearchResultRow row)
    {
        await OpenFileAsync(row.FilePath, activate: true);
        if (row.Match is not { } match || _active?.FilePath is not { } path
            || !string.Equals(path, row.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var document = Editor.Document;
        if (match.Line > document.LineCount)
        {
            return; // the file changed since the search
        }

        var line = document.GetLineByNumber(match.Line);
        var column = Math.Min(match.Column, line.Length + 1);
        var offset = document.GetOffset(match.Line, column);
        var length = Math.Min(match.Length, line.EndOffset - offset);

        Editor.Select(offset, length);
        Editor.ScrollTo(match.Line, column);
        Editor.Focus();
    }

    // ---------- Replace all ----------

    private async void OnReplaceAllClick(object? sender, RoutedEventArgs e)
    {
        if (_lastSearch is not { } last || last.Summary.Matches.Count == 0)
        {
            SearchStatus.Text = L.T("search.findFirst", "Find what to replace first");
            return;
        }

        var replacement = ReplaceText.Text ?? "";
        var files = last.Summary.Matches.Select(m => m.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var message =
            L.T("search.replaceConfirm.text", "Matches: {0:N0} in files: {1:N0}. Replace with “{2}”?\n\n", last.Summary.Matches.Count, files.Count, replacement) +
            L.T("search.replaceConfirm.undo", "In open tabs the replacement can be undone with Ctrl+Z; other files change on disk at once.");
        if (last.Summary.Truncated)
        {
            message += L.T("search.replaceConfirm.limit", "\n\nThe search stopped at {0:N0} matches: only the files found will be changed.", TextSearch.DefaultMaxMatches);
        }

        var answer = await new ConfirmDialog(L.T("search.replaceConfirm.title", "Replace in all files?"), message, saveText: L.T("search.replace", "Replace"), discardText: null)
            .ShowDialog<ConfirmResult>(this);
        if (answer != ConfirmResult.Save)
        {
            return;
        }

        var total = 0;
        var changedFiles = 0;
        var errors = new List<string>();

        foreach (var path in files)
        {
            var tab = FileTab(path);
            try
            {
                int count;
                if (tab?.Document is { } document)
                {
                    // Open file: change the document, so the replacement is one Ctrl+Z step.
                    var (text, n) = TextSearch.ReplaceInText(document.Text, last.Options, replacement);
                    if (n > 0)
                    {
                        using (document.RunUpdate())
                        {
                            document.Replace(0, document.TextLength, text);
                        }
                    }
                    count = n;
                }
                else
                {
                    count = await Task.Run(() => TextSearch.ReplaceInFile(path, last.Options, replacement, (before, after) =>
                    {
                        _history.Add(path, VersionKind.Opened, () => before);
                        _history.Add(path, VersionKind.Replaced, () => after);
                    }));
                }

                if (count > 0)
                {
                    total += count;
                    changedFiles++;
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{System.IO.Path.GetFileName(path)}: {ex.Message}");
            }
        }

        await RunSearchAsync();
        SearchStatus.Text = L.T("search.replaced", "Replaced: {0:N0} in files: {1:N0}", total, changedFiles)
                            + (errors.Count > 0 ? L.T("search.replaceErrors", " · errors: {0}", string.Join("; ", errors.Take(3))) : "");
    }
}
