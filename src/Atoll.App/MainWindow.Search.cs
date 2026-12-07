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
using Atoll.Core.Search;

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

    private void OpenFileSearch(bool replace) => OpenFind(replace);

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
            SearchStatus.Text = "Сначала откройте папку (Ctrl+O)";
            return;
        }

        try
        {
            TextSearch.BuildRegex(options);
        }
        catch (ArgumentException ex)
        {
            _searchRows.Clear();
            SearchStatus.Text = $"Ошибка в регулярном выражении: {ex.Message}";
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
        SearchStatus.Text = "Ищу…";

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
            SearchStatus.Text = "Регулярное выражение слишком сложное: поиск прерван";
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
            ? $"Ничего не найдено · просмотрено файлов: {summary.FilesSearched:N0}"
            : $"Совпадений: {summary.Matches.Count:N0}{(summary.Truncated ? "+" : "")} · файлов: {summary.FilesWithMatches:N0}";
    }

    private async void OnSearchResultTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not SearchResultRow row)
        {
            return;
        }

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
            SearchStatus.Text = "Сначала найдите, что заменить";
            return;
        }

        var replacement = ReplaceText.Text ?? "";
        var files = last.Summary.Matches.Select(m => m.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var message =
            $"Совпадений: {last.Summary.Matches.Count:N0} в файлах: {files.Count:N0}. Заменить на «{replacement}»?\n\n" +
            "В открытых вкладках замену можно отменить через Ctrl+Z, остальные файлы изменятся на диске сразу.";
        if (last.Summary.Truncated)
        {
            message += $"\n\nПоиск остановился на {TextSearch.DefaultMaxMatches:N0} совпадениях: замена коснётся только найденных файлов.";
        }

        var answer = await new ConfirmDialog("Заменить во всех файлах?", message, saveText: "Заменить", discardText: null)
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
                    count = await Task.Run(() => TextSearch.ReplaceInFile(path, last.Options, replacement));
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
        SearchStatus.Text = $"Заменено: {total:N0} в файлах: {changedFiles:N0}"
                            + (errors.Count > 0 ? $" · ошибки: {string.Join("; ", errors.Take(3))}" : "");
    }
}
