using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GitPlugin.Core;
using GitPlugin.Rows;
using Atoll.Core.Localization;

namespace GitPlugin.Views;

/// <summary>
/// "История Git" tab: commit graph of all branches with labels, author and date; filters;
/// details of the selected commit with its files and their diffs.
/// </summary>
public partial class HistoryView : UserControl
{
    private readonly ObservableCollection<CommitRow> _rows = new();
    private readonly ObservableCollection<CommitFileRow> _commitFiles = new();
    private readonly DispatcherTimer _filterDebounce;
    private List<GitCommit> _commits = new();
    private List<GraphRow> _graph = new();
    private GitCommitDetails? _selectedCommit;
    private bool _loading;

    public HistoryView()
    {
        InitializeComponent();

        HistoryList.ItemsSource = _rows;
        CommitFiles.ItemsSource = _commitFiles;
        ListKeys.Attach<CommitRow>(HistoryList);
        ListKeys.Attach<CommitFileRow>(CommitFiles, enter: row => _ = OpenDiffAsync(row));
        HistoryList.SelectionChanged += (_, _) => _ = ShowCommitDetailsAsync();

        _filterDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _filterDebounce.Tick += (_, _) =>
        {
            _filterDebounce.Stop();
            FillRows();
        };
        HistoryFilter.TextChanged += (_, _) =>
        {
            _filterDebounce.Stop();
            _filterDebounce.Start();
        };
        HistoryAllBranches.IsCheckedChanged += (_, _) => _ = LoadAsync();
    }

    internal GitPluginEntry Owner { get; init; } = null!;

    internal void SetStatus(string text) => HistoryStatus.Text = text;

    private void OnFetchClick(object? sender, RoutedEventArgs e) => _ = Owner.SyncAsync("fetch");
    private void OnPullClick(object? sender, RoutedEventArgs e) => _ = Owner.SyncAsync("pull");
    private void OnPushClick(object? sender, RoutedEventArgs e) => _ = Owner.SyncAsync("push");
    private void OnHistoryRefreshClick(object? sender, RoutedEventArgs e) => _ = LoadAsync();

    internal async Task LoadAsync()
    {
        if (Owner.Git is not { } git || _loading)
        {
            return;
        }

        _loading = true;
        HistoryStatus.Text = L.T("git.history.loading", "Loading the history…");
        var selectedHash = (HistoryList.SelectedItem as CommitRow)?.Commit.Hash;
        try
        {
            var all = HistoryAllBranches.IsChecked == true;
            (_commits, _graph) = await Task.Run(async () =>
            {
                var commits = await git.GetLogAsync(all);
                return (commits, CommitGraph.Layout(commits));
            });

            FillRows(selectedHash);

            var limited = _commits.Count >= GitClient.DefaultLogLimit ? L.T("git.history.limited", " (the last {0:N0})", GitClient.DefaultLogLimit) : "";
            HistoryStatus.Text = _commits.Count == 0
                ? L.T("git.history.none", "No commits yet")
                : L.T("git.history.count", "Commits: {0:N0}{1}", _commits.Count, limited);
        }
        catch (Exception ex)
        {
            HistoryStatus.Text = L.T("git.error", "Git error: {0}", ex.Message);
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>
    /// Fills the list from the loaded commits. With a filter the graph is hidden:
    /// lines between non-adjacent commits would be misleading.
    /// </summary>
    private void FillRows(string? selectHash = null)
    {
        var filter = (HistoryFilter.Text ?? "").Trim();
        selectHash ??= (HistoryList.SelectedItem as CommitRow)?.Commit.Hash;
        _rows.Clear();

        if (filter.Length == 0)
        {
            var lanes = _graph.Count == 0 ? 1 : Math.Min(_graph.Max(r => r.LaneCount), 20);
            var width = lanes * GraphCell.LaneWidth + 6;
            for (var i = 0; i < _commits.Count; i++)
            {
                _rows.Add(new CommitRow(_commits[i], _graph[i], width));
            }
        }
        else
        {
            foreach (var commit in _commits)
            {
                if (commit.Subject.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    || commit.Author.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    || commit.Hash.StartsWith(filter, StringComparison.OrdinalIgnoreCase)
                    || commit.Refs.Any(r => r.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                {
                    _rows.Add(new CommitRow(commit, null, 0));
                }
            }
        }

        var toSelect = _rows.FirstOrDefault(r => r.Commit.Hash == selectHash);
        if (toSelect is not null)
        {
            HistoryList.SelectedItem = toSelect;
        }
    }

    // ---------- Commit details ----------

    private async Task ShowCommitDetailsAsync()
    {
        if (Owner.Git is not { } git || HistoryList.SelectedItem is not CommitRow row)
        {
            return;
        }

        try
        {
            var details = await git.GetCommitDetailsAsync(row.Commit.Hash);
            if ((HistoryList.SelectedItem as CommitRow)?.Commit.Hash != details.Hash)
            {
                return; // the selection changed while loading
            }

            _selectedCommit = details;
            var lines = details.Message.Split('\n', 2);
            DetailSubject.Text = lines[0];
            DetailBody.Text = lines.Length > 1 ? lines[1].Trim() : "";
            DetailBody.IsVisible = DetailBody.Text.Length > 0;
            DetailMeta.Text = $"{details.Hash[..7]} · {details.Author} <{details.Email}> · {CommitRow.FormatDate(details.Time)}"
                              + (details.Parents.Count > 1 ? L.T("git.history.merge", " · a merge of {0} parents", details.Parents.Count) : "");
            DetailLabels.ItemsSource = row.Labels;

            _commitFiles.Clear();
            foreach (var file in details.Files)
            {
                _commitFiles.Add(new CommitFileRow(file));
            }

            DetailFilesHeader.Text = details.Parents.Count > 1
                ? L.T("git.history.filesFirstParent", "FILES · {0} (relative to the first parent)", details.Files.Count)
                : L.T("git.history.files", "FILES · {0}", details.Files.Count);
            CommitDetails.IsVisible = true;
            CommitDetailsPlaceholder.IsVisible = false;
        }
        catch (Exception ex)
        {
            HistoryStatus.Text = L.T("git.history.commitFailed", "Could not load the commit: {0}", ex.Message);
        }
    }

    private void OnCommitFileTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CommitFileRow row)
        {
            _ = OpenDiffAsync(row);
        }
    }

    private async Task OpenDiffAsync(CommitFileRow row)
    {
        if (Owner.Git is not { } git || _selectedCommit is not { } commit)
        {
            return;
        }

        try
        {
            var diff = await git.GetCommitFileDiffAsync(commit, row.File);
            var key = $"commit:{commit.Hash}:{row.File.Path}";
            var title = $"{row.FileName} ({commit.Hash[..7]})";
            Owner.OpenDiff(key, title, row.File.Path, diff);
        }
        catch (Exception ex)
        {
            HistoryStatus.Text = L.T("git.diffFailed", "Could not get the changes: {0}", ex.Message);
        }
    }

    private void OnCopyHashClick(object? sender, RoutedEventArgs e)
    {
        if (_selectedCommit is { } commit)
        {
            CopyHash(commit.Hash);
        }
    }

    private void OnRowCopyHashClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CommitRow row)
        {
            CopyHash(row.Commit.Hash);
        }
    }

    private void CopyHash(string hash)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            _ = clipboard.SetTextAsync(hash);
            HistoryStatus.Text = L.T("git.history.hashCopied", "Hash copied: {0}", hash[..7]);
        }
    }

    private void OnCherryPickClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CommitRow row)
        {
            _ = Owner.CherryPickAsync(row.Commit);
        }
    }
}
