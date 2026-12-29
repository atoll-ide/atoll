using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GitPlugin.Core;
using GitPlugin.Rows;
using Atoll.Core.Localization;

namespace GitPlugin.Views;

/// <summary>
/// "Compare: &lt;branch&gt;" tab: how far the current branch and another one went apart, the commits the other one
/// would bring (right click — cherry-pick) and the files that differ (click — the diff).
/// </summary>
public partial class CompareView : UserControl
{
    private readonly ObservableCollection<CommitRow> _commits = new();
    private readonly ObservableCollection<CommitFileRow> _files = new();
    private bool _loading;

    public CompareView()
    {
        InitializeComponent();
        CommitList.ItemsSource = _commits;
        FileList.ItemsSource = _files;
        ListKeys.Attach<CommitRow>(CommitList);
        ListKeys.Attach<CommitFileRow>(FileList, enter: row => _ = OpenDiffAsync(row));
    }

    internal GitPluginEntry Owner { get; init; } = null!;

    /// <summary>The branch compared with the current one.</summary>
    internal string Branch { get; init; } = "";

    private void OnRefreshClick(object? sender, RoutedEventArgs e) => _ = LoadAsync();

    internal async Task LoadAsync()
    {
        if (Owner.Git is not { } git || _loading)
        {
            return;
        }

        _loading = true;
        Summary.Text = L.T("git.compare.loading", "Comparing…");
        try
        {
            var status = await git.GetStatusAsync();
            var current = status.Branch ?? L.T("git.detachedHead", "detached HEAD");
            Title.Text = $"{current} ↔ {Branch}";

            var result = await git.CompareWithAsync(Branch);
            Summary.Text = L.T("git.compare.summary", "Only in {0}: {1}. Only in {2}: {3}. Changes between them: {4}.",
                current, L.Plural("git.compare.commits", result.Ahead, "{0} commit", "{0} commits", result.Ahead),
                Branch, L.Plural("git.compare.commits", result.Behind, "{0} commit", "{0} commits", result.Behind),
                L.Plural("git.compare.files", result.Files.Count, "{0} file", "{0} files", result.Files.Count));

            _commits.Clear();
            foreach (var commit in result.Incoming)
            {
                _commits.Add(new CommitRow(commit, null, 0));
            }

            _files.Clear();
            foreach (var file in result.Files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
            {
                _files.Add(new CommitFileRow(file));
            }

            CommitsHeader.Text = L.T("git.compare.incoming", "COMMITS ONLY IN {0} · {1}", Branch, result.Behind);
            FilesHeader.Text = L.T("git.compare.files.header", "FILES · {0} (click — what {1} has differently)", result.Files.Count, Branch);
        }
        catch (Exception ex)
        {
            Summary.Text = L.T("git.error", "Git error: {0}", ex.Message);
        }
        finally
        {
            _loading = false;
        }
    }

    private void OnFileTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CommitFileRow row)
        {
            _ = OpenDiffAsync(row);
        }
    }

    private async Task OpenDiffAsync(CommitFileRow row)
    {
        if (Owner.Git is not { } git)
        {
            return;
        }

        try
        {
            var diff = await git.GetBranchFileDiffAsync(Branch, row.File);
            Owner.OpenDiff($"compare:{Branch}:{row.File.Path}", $"{Path.GetFileName(row.File.Path)} (→ {Branch})", row.File.Path, diff);
        }
        catch (Exception ex)
        {
            Summary.Text = L.T("git.diffFailed", "Could not get the changes: {0}", ex.Message);
        }
    }

    private async void OnCherryPickClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CommitRow row)
        {
            await Owner.CherryPickAsync(row.Commit);
            await LoadAsync();
        }
    }
}
