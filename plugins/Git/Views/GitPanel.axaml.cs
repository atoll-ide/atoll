using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using GitPlugin.Core;
using GitPlugin.Rows;
using Atoll.Sdk.UI;
using Atoll.Core.Localization;

namespace GitPlugin.Views;

/// <summary>
/// The "Git" tab of the left island: current branch with the branch list, fetch / pull / push,
/// changes with staging, diff on click, commit.
/// </summary>
public partial class GitPanel : UserControl
{
    private readonly ObservableCollection<GitChangeRow> _rows = new();
    private readonly ObservableCollection<BranchRow> _branchRows = new();
    private List<GitBranch> _branches = new();
    private bool _busy;

    public GitPanel()
    {
        InitializeComponent();

        GitChanges.ItemsSource = _rows;
        BranchList.ItemsSource = _branchRows;
        ListKeys.Attach<GitChangeRow>(GitChanges, enter: row => _ = OpenDiffAsync(row), space: row => _ = ToggleStagedAsync(row));
        ListKeys.Attach<BranchRow>(BranchList, enter: row => _ = SwitchBranchAsync(row.Branch!));
        BranchFilter.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down)
            {
                e.Handled = true;
                ListKeys.FocusRow(BranchList);
            }
        };
        // Section headers ("LOCAL", "ON THE SERVER") are titles, not branches: never shown as chosen.
        BranchList.SelectionChanged += (_, _) =>
        {
            if (BranchList.SelectedItem is BranchRow { IsHeader: true })
            {
                BranchList.SelectedItem = null;
            }
        };

        CommitMessage.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                _ = CommitAsync();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        BranchFilter.TextChanged += (_, _) => FillBranchRows();
        BranchFlyout.Opened += async (_, _) =>
        {
            BranchFilter.Text = "";
            BranchFilter.Focus();
            await LoadBranchesAsync();
        };
        NewBranchName.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _ = CreateBranchAsync();
                e.Handled = true;
            }
        };
    }

    internal GitPluginEntry Owner { get; init; } = null!;

    private GitClient? Git => Owner.Git;

    /// <summary>The drop-down of the branch button.</summary>
    private Flyout BranchFlyout => (Flyout)BranchButton.Flyout!;

    internal void SetMessage(string text) => GitMessage.Text = text;

    internal void FocusCommitMessage() => CommitMessage.Focus();

    private bool _focusChanges;

    /// <summary>The panel was asked for with the keyboard: it goes to the changes once they are read.</summary>
    internal void FocusChangesOnRefresh() => _focusChanges = true;

    internal void OpenBranches() => BranchFlyout.ShowAt(BranchButton);

    /// <summary>Another folder is being opened.</summary>
    internal void Clear()
    {
        _rows.Clear();
        GitBranch.Text = "";
        CommitArea.IsVisible = false;
        ShowRepositoryControls(false);
    }

    /// <summary>Branch and Pull/Push rows only make sense in a repository; without one only the message stays.</summary>
    private void ShowRepositoryControls(bool show)
    {
        BranchBar.IsVisible = show;
        SyncRow.IsVisible = show;
    }

    // ---------- Status ----------


    private void OnTrustFolderClick(object? sender, RoutedEventArgs e) => Owner.TrustFolder();

    /// <summary>
    /// The strip of the operation in progress: what it is, how far it got, what to do now. The commit box stays
    /// only for a merge (its commit takes the message git prepared, or the user's); a rebase, cherry-pick or
    /// revert goes on with "Continue".
    /// </summary>
    private void ShowOperation(GitOperation operation, int conflicts)
    {
        OperationBar.IsVisible = operation.InProgress;
        CommitArea.IsVisible = !operation.InProgress || operation.Kind == GitOperationKind.Merge;
        if (!operation.InProgress)
        {
            _mergeMessageShown = false;
            return;
        }

        var commit = operation.Subject is { } subject ? $"{operation.Commit}: {subject}" : operation.Commit ?? "";
        OperationText.Text = operation.Kind switch
        {
            GitOperationKind.Rebase => L.T("git.operation.rebase", "Rebase of {0} onto {1}", operation.Branch ?? "HEAD", operation.Target ?? "?"),
            GitOperationKind.Merge => L.T("git.operation.merge", "Merging {0}", operation.Target ?? "?"),
            GitOperationKind.CherryPick => L.T("git.operation.cherryPick", "Cherry-pick of {0}", commit),
            GitOperationKind.Revert => L.T("git.operation.revert", "Revert of {0}", commit),
            _ => L.T("git.operation.am", "Applying patches"),
        };

        var progress = operation.Kind switch
        {
            GitOperationKind.Rebase when operation.Total > 0 => L.T("git.operation.step", "Commit {0} of {1}: {2}", operation.Step, operation.Total, commit),
            GitOperationKind.ApplyMailbox when operation.Total > 0 => L.T("git.operation.patch", "Patch {0} of {1}", operation.Step, operation.Total),
            GitOperationKind.CherryPick or GitOperationKind.Revert when operation.Remaining > 1 =>
                L.Plural("git.operation.left", operation.Remaining, "{0} commit left with this one", "{0} commits left with this one", operation.Remaining),
            _ => "",
        };
        var state = conflicts > 0
            ? L.Plural("git.operation.conflictsLeft", conflicts, "{0} file with conflicts: resolve it and mark it resolved (✓)", "{0} files with conflicts: resolve them and mark them resolved (✓)", conflicts)
            : operation.Kind == GitOperationKind.Merge
                ? L.T("git.operation.mergeReady", "Conflicts resolved: commit the merge below")
                : L.T("git.operation.ready", "Conflicts resolved: continue");
        OperationDetail.Text = progress.Length > 0 ? progress + "\n" + state : state;

        // A merge is finished by its commit below; the button does the same for the other operations.
        ContinueButton.IsVisible = operation.Kind != GitOperationKind.Merge;
        ContinueButton.IsEnabled = conflicts == 0;
        SkipButton.IsVisible = operation.CanSkip;

        if (operation.Kind == GitOperationKind.Merge && !_mergeMessageShown && string.IsNullOrWhiteSpace(CommitMessage.Text))
        {
            _mergeMessageShown = true;
            _ = FillMergeMessageAsync();
        }
    }

    private bool _mergeMessageShown;

    private async Task FillMergeMessageAsync()
    {
        if (Git is { } git && await git.GetMergeMessageAsync() is { } message && string.IsNullOrWhiteSpace(CommitMessage.Text))
        {
            CommitMessage.Text = message;
        }
    }

    private void OnContinueClick(object? sender, RoutedEventArgs e) => _ = Owner.ContinueOperationAsync();

    private void OnSkipClick(object? sender, RoutedEventArgs e) => _ = Owner.SkipOperationAsync();

    private void OnAbortClick(object? sender, RoutedEventArgs e) => _ = Owner.AbortOperationAsync();

    private void OnBranchMergeClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is BranchRow { Branch: { } branch })
        {
            BranchFlyout.Hide();
            _ = Owner.MergeBranchAsync(branch.Name);
        }
    }

    private void OnBranchRebaseClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is BranchRow { Branch: { } branch })
        {
            BranchFlyout.Hide();
            _ = Owner.RebaseOntoAsync(branch.Name);
        }
    }

    internal async Task RefreshAsync()
    {
        TrustFolderButton.IsVisible = Git is null && Owner.IsUntrusted;
        if (Git is not { } git)
        {
            _focusChanges = false;
            _rows.Clear();
            GitBranch.Text = "";
            GitSync.IsVisible = false;
            GitMessage.Text = Owner.RootFolder is null
                ? L.T("git.openFolder", "Open a project folder (Ctrl+O), and its branch and changes appear here.")
                : Owner.IsUntrusted
                    ? L.T("git.restricted", "Restricted mode: Git does not run in a folder you do not trust yet — through its settings the folder could run programs.")
                    : L.T("git.notRepository", "This folder is not a git repository (or git is not installed).");
            CommitArea.IsVisible = false;
            ShowRepositoryControls(false);
            return;
        }

        if (_busy)
        {
            return;
        }

        _busy = true;
        try
        {
            var status = await git.GetStatusAsync();
            Owner.Status = status;
            var operation = await git.GetOperationAsync();
            Owner.Operation = operation;
            ShowOperation(operation, status.Changes.Count(c => c.IsConflict));
            ShowRepositoryControls(true);
            GitMessage.Text = "";

            // A rebase works on a detached HEAD: the branch being rebased is what matters.
            var branch = operation is { Kind: GitOperationKind.Rebase, Branch: { } rebased } ? rebased
                : status.IsDetached ? L.T("git.detachedHead", "detached HEAD") : status.Branch ?? "?";
            GitBranch.Text = branch;
            // Only what needs doing: commits to send (↑) or to get (↓); nothing when the branch is even with the server.
            var sync = string.Join(" ", new[] { status.Ahead > 0 ? $"↑{status.Ahead}" : null, status.Behind > 0 ? $"↓{status.Behind}" : null }
                .Where(s => s is not null));
            GitSync.Text = sync;
            GitSync.IsVisible = status.Upstream is not null && sync.Length > 0;
            ToolTip.SetTip(GitSync, L.T("git.sync.tip", "Commits to send: {0} · to get: {1}", status.Ahead, status.Behind));

            // The rows are new after every change: the keyboard stays at the same file, or at the same place.
            var focused = GitChanges.IsKeyboardFocusWithin || _focusChanges;
            _focusChanges = false;
            var chosen = GitChanges.SelectedItem as GitChangeRow;
            var place = GitChanges.SelectedIndex;
            // A file staged with Space leaves its group: the next one there is chosen, then the one before.
            var candidates = chosen is null ? [] : new[] { chosen }.Concat(_rows.Skip(place + 1)).Concat(_rows.Take(Math.Max(place, 0)).Reverse())
                .Where(r => r.Change is not null && r.IsStagedRow == chosen.IsStagedRow).ToList();
            _rows.Clear();
            var conflicts = status.Changes.Where(c => c.IsConflict).ToList();
            var staged = status.Changes.Where(c => c.HasStagedChange).ToList();
            var unstaged = status.Changes.Where(c => c.HasUnstagedChange && !c.IsConflict).ToList();

            // Conflicts first: nothing can be committed until they are resolved.
            if (conflicts.Count > 0)
            {
                _rows.Add(GitChangeRow.Header(L.T("git.header.conflicts", "CONFLICTS · {0}", conflicts.Count)));
                foreach (var change in conflicts)
                {
                    _rows.Add(GitChangeRow.ForChange(change, staged: false));
                }
            }

            if (staged.Count > 0)
            {
                _rows.Add(GitChangeRow.Header(L.T("git.header.staged", "STAGED · {0}", staged.Count)));
                foreach (var change in staged)
                {
                    _rows.Add(GitChangeRow.ForChange(change, staged: true));
                }
            }

            if (unstaged.Count > 0)
            {
                _rows.Add(GitChangeRow.Header(L.T("git.header.changes", "CHANGES · {0}", unstaged.Count)));
                foreach (var change in unstaged)
                {
                    _rows.Add(GitChangeRow.ForChange(change, staged: false));
                }
            }

            var now = _rows.Where(r => r.Change is not null).ToDictionary(r => (r.Change!.Path, r.IsStagedRow));
            GitChanges.SelectedItem = candidates.Take(focused ? candidates.Count : 1)
                .Select(r => now.GetValueOrDefault((r.Change!.Path, r.IsStagedRow))).FirstOrDefault(r => r is not null);
            if (focused && _rows.Count > 0)
            {
                ListKeys.FocusRowLater(GitChanges, place);
            }
            else if (focused)
            {
                CommitMessage.Focus();
            }

            if (status.Changes.Count == 0)
            {
                GitMessage.Text = L.T("git.noChanges", "No changes");
            }
        }
        catch (Exception ex)
        {
            GitMessage.Text = L.T("git.error", "Git error: {0}", ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    // ---------- Staging ----------

    private void OnGitRowActionClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is GitChangeRow row)
        {
            _ = ToggleStagedAsync(row);
        }
    }

    /// <summary>The button of the row: stage, unstage or mark the conflict resolved.</summary>
    private async Task ToggleStagedAsync(GitChangeRow row)
    {
        if (Git is not { } git || row.Change is not { } change)
        {
            return;
        }

        if (change.IsConflict && !await ConfirmResolvedAsync(git, change))
        {
            return;
        }

        var result = row.IsStagedRow
            ? await git.UnstageAsync(new[] { change.Path }, Owner.Status?.IsInitial == true)
            : await git.StageAsync(new[] { change.Path });
        if (!result.Success)
        {
            GitMessage.Text = result.Message;
        }

        await RefreshAsync();
    }

    /// <summary>
    /// "✓" on a conflicted file: git add marks it resolved. Saved first; if conflict markers are still in
    /// it, they would go into the commit — ask.
    /// </summary>
    private async Task<bool> ConfirmResolvedAsync(GitClient git, GitChange change)
    {
        var host = Owner.Host;
        if (host.HasUnsavedFiles)
        {
            await host.SaveAllAsync();
        }

        var path = git.FullPath(change.Path);
        string text;
        try
        {
            text = System.IO.File.Exists(path) ? Atoll.Core.Files.TextFile.Read(path).Text : "";
        }
        catch (Exception)
        {
            text = "";
        }

        if (!Atoll.Core.Editing.MergeConflicts.HasMarkers(text))
        {
            return true;
        }

        var answer = await new ConfirmDialog(L.T("git.conflictsLeft.title", "The File Still Has Conflicts"),
                L.T("git.conflictsLeft.text", "“{0}” still has <<<<<<< / >>>>>>> markers. If you mark the file resolved, they go into the commit.", System.IO.Path.GetFileName(path)),
                saveText: L.T("git.conflictsLeft.mark", "Mark Anyway"), discardText: null)
            .ShowDialog<ConfirmResult>(host.Window);
        return answer == ConfirmResult.Save;
    }

    /// <summary>
    /// "⋯": what is used less often than pull, push and history — fetch, the stash with the saved changes,
    /// stage all, refresh.
    /// </summary>
    private async void OnMoreClick(object? sender, RoutedEventArgs e)
    {
        if (Git is not { } git)
        {
            return;
        }

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        void Add(string text, Action action, string? tip = null)
        {
            var item = new MenuItem { Header = text };
            if (tip is not null)
            {
                ToolTip.SetTip(item, tip);
            }

            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        Add(L.T("git.fetch.menu", "Fetch"), () => _ = Owner.SyncAsync("fetch"),
            L.T("git.fetch.tip", "Find out what is new on the server without changing anything here (git fetch)"));
        menu.Items.Add(new Separator());
        Add(L.T("git.stash.save", "Stash the Changes…"), () => _ = Owner.StashAsync(),
            L.T("git.stash.tip", "Put the changes aside and bring them back later (git stash)"));
        menu.Items.Add(await StashesMenuAsync(git));
        menu.Items.Add(new Separator());
        Add(L.T("git.stageAll.menu", "Stage All Changes"), () => _ = StageAllAsync());
        Add(L.T("git.refresh", "Refresh"), () => _ = RefreshAsync());
        menu.ShowAt(MoreButton);
    }

    internal async Task StageAllAsync()
    {
        if (Git is not { } git)
        {
            return;
        }

        foreach (var conflict in Owner.Status?.Changes.Where(c => c.IsConflict).ToList() ?? [])
        {
            if (!await ConfirmResolvedAsync(git, conflict))
            {
                return;
            }
        }

        var result = await git.StageAllAsync();
        if (!result.Success)
        {
            GitMessage.Text = result.Message;
        }

        await RefreshAsync();
    }

    // ---------- Diff ----------

    private void OnGitRowTapped(object? sender, TappedEventArgs e)
    {
        // A tap on the +/− button is not a request to open the diff.
        if (e.Source is Visual source && (source is Button || source.FindAncestorOfType<Button>() is not null))
        {
            return;
        }

        if ((sender as Control)?.DataContext is GitChangeRow row)
        {
            _ = OpenDiffAsync(row);
        }
    }

    private async Task OpenDiffAsync(GitChangeRow row)
    {
        if (Git is not { } git || row.Change is not { } change)
        {
            return;
        }

        try
        {
            var diff = await git.GetDiffAsync(change, row.IsStagedRow);
            if (string.IsNullOrWhiteSpace(diff))
            {
                GitMessage.Text = L.T("git.noTextDiff", "No text differences (for example, only the permissions changed)");
                return;
            }

            var key = $"{(row.IsStagedRow ? "staged" : "work")}:{change.Path}";
            var title = row.IsStagedRow ? L.T("git.diffTitle.staged", "{0} (staged)", row.FileName) : L.T("git.diffTitle.changes", "{0} (changes)", row.FileName);
            Owner.OpenDiff(key, title, change.Path, diff);
        }
        catch (Exception ex)
        {
            GitMessage.Text = L.T("git.diffFailed", "Could not get the changes: {0}", ex.Message);
        }
    }

    // ---------- Commit ----------

    private void OnCommitClick(object? sender, RoutedEventArgs e) => _ = CommitAsync();

    private async Task CommitAsync()
    {
        if (Git is not { } git)
        {
            return;
        }

        var host = Owner.Host;
        if (Owner.Status?.Changes.Count(c => c.IsConflict) is > 0 and var conflicts)
        {
            GitMessage.Text = L.T("git.resolveFirst", "Resolve the conflicts first ({0}) and mark the files resolved (✓)", conflicts);
            return;
        }

        var message = (CommitMessage.Text ?? "").Trim();
        if (message.Length == 0)
        {
            GitMessage.Text = L.T("git.writeMessage", "Write a commit message");
            CommitMessage.Focus();
            return;
        }

        // Unsaved files would not get into the commit: offer to save them first.
        if (host.HasUnsavedFiles)
        {
            var save = await new ConfirmDialog(L.T("git.unsaved.title", "There Are Unsaved Files"),
                    L.T("git.unsaved.text", "Unsaved changes do not go into the commit. Save them now?"),
                    saveText: L.T("git.unsaved.saveAll", "Save All"), discardText: L.T("git.unsaved.without", "Commit Without Them"))
                .ShowDialog<ConfirmResult>(host.Window);
            if (save == ConfirmResult.Cancel)
            {
                return;
            }

            if (save == ConfirmResult.Save)
            {
                await host.SaveAllAsync();
            }
        }

        await RefreshAsync();
        // A merge whose conflicts were resolved to the current branch's text still gets its merge commit.
        var merging = Owner.Operation.Kind == GitOperationKind.Merge;
        if (Owner.Status is not { } status || (status.Changes.Count == 0 && !merging))
        {
            GitMessage.Text = L.T("git.nothingToCommit", "Nothing to commit: no changes");
            return;
        }

        if (!merging && !status.Changes.Any(c => c.HasStagedChange))
        {
            var all = await new ConfirmDialog(L.T("git.emptyIndex.title", "Nothing Is Staged"),
                    L.T("git.emptyIndex.text", "No files are staged. Stage all changes and commit?"),
                    saveText: L.T("git.emptyIndex.stageAll", "Stage All and Commit"), discardText: null)
                .ShowDialog<ConfirmResult>(host.Window);
            if (all != ConfirmResult.Save)
            {
                return;
            }

            var add = await git.StageAllAsync();
            if (!add.Success)
            {
                GitMessage.Text = add.Message;
                return;
            }
        }

        var result = await git.CommitAsync(message);
        if (!result.Success)
        {
            // Typical: user.name / user.email not configured, or a hook rejected the commit.
            GitMessage.Text = result.Message;
            await RefreshAsync();
            return;
        }

        CommitMessage.Text = "";
        await RefreshAsync();
        var firstLine = message.Split('\n')[0];
        host.SetStatus(L.T("git.committed.status", "Commit created: {0}", firstLine));
        GitMessage.Text = L.T("git.committed", "Commit created. To send it to the server, click “Push” (↑).");
        await Owner.RefreshHistoryIfOpenAsync();
    }

    // ---------- Sync and history buttons ----------

    private void OnPullClick(object? sender, RoutedEventArgs e) => _ = Owner.SyncAsync("pull");
    private void OnPushClick(object? sender, RoutedEventArgs e) => _ = Owner.SyncAsync("push");
    private void OnShowHistoryClick(object? sender, RoutedEventArgs e) => _ = Owner.OpenHistoryAsync();

    // ---------- Stash ----------

    /// <summary>"Stashes ▸": the changes put aside, with what can be done to each.</summary>
    private async Task<MenuItem> StashesMenuAsync(GitClient git)
    {
        var stashesItem = new MenuItem { Header = L.T("git.stash.list", "Stashes") };
        List<GitStash> stashes;
        try
        {
            stashes = await git.GetStashesAsync();
        }
        catch (Exception ex)
        {
            stashesItem.Items.Add(new MenuItem { Header = L.T("git.error", "Git error: {0}", ex.Message), IsEnabled = false });
            return stashesItem;
        }

        foreach (var item in stashes)
        {
            var entry = new MenuItem { Header = $"{item.Message} · {CommitRow.FormatDate(item.Time)}" };
            void Add(string text, Func<Task> action)
            {
                var sub = new MenuItem { Header = text };
                sub.Click += (_, _) => _ = action();
                entry.Items.Add(sub);
            }

            Add(L.T("git.stash.pop", "Bring Back and Delete"), () => Owner.ApplyStashAsync(item, drop: true));
            Add(L.T("git.stash.apply", "Bring Back, Keep in the List"), () => Owner.ApplyStashAsync(item, drop: false));
            Add(L.T("git.stash.show", "Show the Changes"), () => ShowStashAsync(git, item));
            Add(L.T("git.stash.drop", "Delete…"), () => Owner.DropStashAsync(item));
            stashesItem.Items.Add(entry);
        }

        if (stashes.Count == 0)
        {
            stashesItem.Items.Add(new MenuItem { Header = L.T("git.stash.none", "Nothing put aside yet"), IsEnabled = false });
        }

        return stashesItem;
    }

    private async Task ShowStashAsync(GitClient git, GitStash stash)
    {
        try
        {
            var diff = await git.GetStashDiffAsync(stash.Ref);
            Owner.OpenDiff($"stash:{stash.Time.ToUnixTimeSeconds()}", $"{stash.Ref} · {stash.Message}", ".", diff);
        }
        catch (Exception ex)
        {
            GitMessage.Text = L.T("git.diffFailed", "Could not get the changes: {0}", ex.Message);
        }
    }

    private void OnBranchCompareClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is BranchRow { Branch: { } branch })
        {
            BranchFlyout.Hide();
            _ = Owner.OpenComparisonAsync(branch.Name);
        }
    }

    // ---------- Branches ----------

    private async Task LoadBranchesAsync()
    {
        if (Git is not { } git)
        {
            return;
        }

        try
        {
            _branches = await git.GetBranchesAsync();
            FillBranchRows();
        }
        catch (Exception ex)
        {
            GitMessage.Text = L.T("git.error", "Git error: {0}", ex.Message);
        }
    }

    private void FillBranchRows()
    {
        var filter = (BranchFilter.Text ?? "").Trim();
        bool Match(GitBranch b) => filter.Length == 0 || b.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);

        _branchRows.Clear();
        var local = _branches.Where(b => !b.IsRemote && Match(b))
            .OrderByDescending(b => b.IsCurrent).ToList();
        var remote = _branches.Where(b => b.IsRemote && Match(b)).ToList();

        if (local.Count > 0)
        {
            _branchRows.Add(BranchRow.Header(L.T("git.branches.local", "LOCAL")));
            foreach (var b in local) _branchRows.Add(BranchRow.For(b));
        }

        if (remote.Count > 0)
        {
            _branchRows.Add(BranchRow.Header(L.T("git.branches.remote", "ON THE SERVER")));
            foreach (var b in remote) _branchRows.Add(BranchRow.For(b));
        }
    }

    private void OnBranchRowTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is BranchRow { Branch: { } branch })
        {
            _ = SwitchBranchAsync(branch);
        }
    }

    private void OnBranchSwitchClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is BranchRow { Branch: { } branch })
        {
            _ = SwitchBranchAsync(branch);
        }
    }

    private async Task SwitchBranchAsync(GitBranch branch)
    {
        BranchFlyout.Hide();
        if (Git is not { } git || branch.IsCurrent)
        {
            return;
        }

        // A remote branch: switch to the local branch with the same name, or create one that tracks it.
        GitResult result;
        if (branch.IsRemote)
        {
            var localName = branch.Name[(branch.Name.IndexOf('/') + 1)..];
            result = _branches.Any(b => !b.IsRemote && b.Name == localName)
                ? await git.SwitchAsync(localName)
                : await git.SwitchToRemoteAsync(branch.Name);
        }
        else
        {
            result = await git.SwitchAsync(branch.Name);
        }

        await Owner.AfterGitChangeAsync(result, L.T("git.switched", "Switched to the branch {0}", branch.Name));
        if (result.Success)
        {
            await Owner.Host.ReloadOpenFilesFromDiskAsync();
        }
    }

    private void OnCreateBranchClick(object? sender, RoutedEventArgs e) => _ = CreateBranchAsync();

    private async Task CreateBranchAsync()
    {
        var name = (NewBranchName.Text ?? "").Trim();
        if (Git is not { } git || name.Length == 0)
        {
            NewBranchName.Focus();
            return;
        }

        BranchFlyout.Hide();
        var result = await git.CreateBranchAsync(name);
        if (result.Success)
        {
            NewBranchName.Text = "";
        }

        await Owner.AfterGitChangeAsync(result, L.T("git.branchCreated", "Branch created: {0}", name));
    }

    private async void OnBranchRenameClick(object? sender, RoutedEventArgs e)
    {
        if (Git is not { } git || (sender as Control)?.DataContext is not BranchRow { Branch: { IsRemote: false } branch })
        {
            return;
        }

        BranchFlyout.Hide();
        var newName = await new InputDialog(L.T("git.renameBranch.title", "Rename Branch"), L.T("git.renameBranch.prompt", "New name for “{0}”:", branch.Name), branch.Name, L.T("git.renameBranch.button", "Rename"))
            .ShowDialog<string?>(Owner.Host.Window);
        if (string.IsNullOrWhiteSpace(newName) || newName == branch.Name)
        {
            return;
        }

        await Owner.AfterGitChangeAsync(await git.RenameBranchAsync(branch.Name, newName), L.T("git.branchRenamed", "Branch renamed: {0}", newName));
    }

    private async void OnBranchDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (Git is not { } git || (sender as Control)?.DataContext is not BranchRow { Branch: { IsRemote: false } branch })
        {
            return;
        }

        BranchFlyout.Hide();
        if (branch.IsCurrent)
        {
            GitMessage.Text = L.T("git.cannotDeleteCurrent", "The current branch cannot be deleted: switch to another one first");
            return;
        }

        var window = Owner.Host.Window;
        var confirm = await new ConfirmDialog(L.T("git.deleteBranch.title", "Delete the Branch?"),
                L.T("git.deleteBranch.text", "Delete the local branch “{0}”? The branch on the server (if any) stays.", branch.Name),
                saveText: L.T("git.deleteBranch.button", "Delete"), discardText: null)
            .ShowDialog<ConfirmResult>(window);
        if (confirm != ConfirmResult.Save)
        {
            return;
        }

        var result = await git.DeleteBranchAsync(branch.Name, force: false);
        if (!result.Success && result.Message.Contains("not fully merged"))
        {
            var force = await new ConfirmDialog(L.T("git.notMerged.title", "The Branch Is Not Merged"),
                    L.T("git.notMerged.text", "The branch “{0}” has commits that no other branch has. They will be lost. Delete anyway?", branch.Name),
                    saveText: L.T("git.notMerged.button", "Delete with the Commits"), discardText: null)
                .ShowDialog<ConfirmResult>(window);
            if (force != ConfirmResult.Save)
            {
                return;
            }

            result = await git.DeleteBranchAsync(branch.Name, force: true);
        }

        await Owner.AfterGitChangeAsync(result, L.T("git.branchDeleted", "Branch deleted: {0}", branch.Name));
    }
}
