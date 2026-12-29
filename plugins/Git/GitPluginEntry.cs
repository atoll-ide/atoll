using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Input;
using GitPlugin.Core;
using GitPlugin.Views;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace GitPlugin;

/// <summary>
/// Git as a plugin: the "Git" tab of the left island, the history view, palette commands and
/// branch names for the terminal. Holds the repository of the open folder and what the views share.
/// Works through the installed git command line.
/// </summary>
public sealed class GitPluginEntry : IIdePlugin
{
    private const string HistoryKey = "git.history";

    private readonly List<IDisposable> _registrations = new();
    private GitNamesCache _terminalNames = new();
    private IIdeHost? _host;
    private GitPanel? _panel;
    private HistoryView? _history;
    private ISidePanel? _side;
    private bool _syncBusy;
    private TreeMarksProvider? _marks;
    private EditorGutter? _gutter;

    internal IIdeHost Host => _host ?? throw new InvalidOperationException("The git plugin is not active");

    /// <summary>The open folder; null also after the plugin was turned off.</summary>
    internal string? RootFolder => _host?.RootFolder;

    /// <summary>Repository of the open folder, or null (no folder, not a repository, no git).</summary>
    internal GitClient? Git { get; private set; }

    /// <summary>Last status shown in the Git tab (also shown in the file tree).</summary>
    internal GitStatus? Status
    {
        get => _status;
        set
        {
            _status = value;
            if (value is not null)
            {
                _marks?.ShowStatus(value);
            }
        }
    }

    private GitStatus? _status;

    public void Activate(IIdeHost host)
    {
        _host = host;

        // The panel is built the first time the tab is opened: nothing to pay for at startup.
        _side = host.AddSidePanel(new SidePanelOptions
        {
            Id = "git", Title = "Git", ToolTip = "Ctrl+Shift+G", Icon = Atoll.Sdk.UI.Icons.Git,
            CreateContent = () => EnsurePanel(), Shown = () => _ = EnsurePanel().RefreshAsync(),
        });
        _registrations.Add(_side);

        void Command(string id, string title, KeyGesture? gesture, Action action) =>
            _registrations.Add(host.AddCommand(id, title, gesture, action));

        Command("git.showChanges", L.T("git.command.showChanges", "Git: Show Changes"), new KeyGesture(Key.G, KeyModifiers.Control | KeyModifiers.Shift), () =>
        {
            EnsurePanel().FocusChangesOnRefresh();
            Show();
            _ = EnsurePanel().RefreshAsync();
        });
        Command("git.commit", L.T("git.command.commit", "Git: Commit"), null, () =>
        {
            Show();
            EnsurePanel().FocusCommitMessage();
        });
        Command("git.stageAll", L.T("git.command.stageAll", "Git: Stage All"), null, () => _ = EnsurePanel().StageAllAsync());
        Command("git.history", L.T("git.command.history", "Git: History and Branch Graph"), null, () => _ = OpenHistoryAsync());
        Command("git.switchBranch", L.T("git.command.switchBranch", "Git: Switch or Create Branch"), null, () =>
        {
            Show();
            EnsurePanel().OpenBranches();
        });
        Command("git.pull", L.T("git.command.pull", "Git: Pull — Get Changes"), null, () => _ = SyncAsync("pull"));
        Command("git.push", L.T("git.command.push", "Git: Push — Send Commits"), null, () => _ = SyncAsync("push"));
        Command("git.fetch", L.T("git.command.fetch", "Git: Fetch — Check the Server"), null, () => _ = SyncAsync("fetch"));
        Command("git.stash", L.T("git.command.stash", "Git: Stash the Changes"), null, () => _ = StashAsync());
        Command("git.blame", L.T("git.command.blame", "Git: Line Authors (Blame) — Show or Hide"), null, () => _ = _gutter?.ToggleBlameAsync());

        _marks = new TreeMarksProvider(this);
        _registrations.Add(host.AddFileDecorations(_marks));
        _gutter = new EditorGutter(this);
        _gutter.Attach(host.Editor);
        _marks.Changed += () => _gutter?.OnStatusChanged();

        _terminalNames = new GitNamesCache(host.IsTrusted);
        host.RootFolderChanged += OnRootFolderChanged;
        host.TrustChanged += OnRootFolderChanged; // trusted now: git starts; trust taken away: it stops
        host.FileSaved += OnFileSaved;
        host.WindowActivated += OnWindowActivated;
        host.FilesChangedOnDisk += OnWindowActivated;
        host.SetTerminalGitNames(_terminalNames);

        if (host.RootFolder is not null)
        {
            _ = DetectRepositoryAsync();
        }
    }

    public void Deactivate()
    {
        if (_host is not { } host)
        {
            return;
        }

        host.RootFolderChanged -= OnRootFolderChanged;
        host.TrustChanged -= OnRootFolderChanged;
        host.FileSaved -= OnFileSaved;
        host.WindowActivated -= OnWindowActivated;
        host.FilesChangedOnDisk -= OnWindowActivated;
        host.SetTerminalGitNames(null);
        host.CloseView(HistoryKey);

        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _registrations.Clear();
        _panel = null;
        _history = null;
        _side = null;
        _marks = null;
        _gutter?.Detach();
        _gutter = null;
        Git = null;
        Status = null;
        _host = null;
    }

    private bool IsActive => _host is not null;

    private GitPanel EnsurePanel() => _panel ??= new GitPanel { Owner = this };

    private void Show() => _side?.Show();

    // ---------- Host events ----------

    private void OnRootFolderChanged() => _ = DetectRepositoryAsync();

    // Files may change outside the IDE (terminal, another editor), or by saving: refresh what is visible.
    private void OnFileSaved(string path) => _ = RefreshPanelIfVisibleAsync();

    // Also when files are created, deleted or renamed outside the IDE while the window is not left.
    private void OnWindowActivated() => _ = RefreshPanelIfVisibleAsync();

    /// <summary>The file tree's marks: after anything that may change the status.</summary>
    internal void RefreshTreeMarks() => _marks?.RefreshSoon();

    /// <summary>Files git reports as conflicted (full paths), from the last status.</summary>
    internal IReadOnlySet<string> ConflictPaths => _marks?.Conflicts ?? new HashSet<string>();

    /// <summary>
    /// The open folder is not trusted: git does not run there at all — a folder from elsewhere could run
    /// programs through its .git/config, hooks or filters (docs/SECURITY.md, S1 and S3).
    /// </summary>
    internal bool IsUntrusted => Host.RootFolder is { } folder && !Host.IsTrusted(folder);

    /// <summary>The user pressed "Доверять папке" in the Git tab.</summary>
    internal void TrustFolder() => Host.TrustRootFolder();

    /// <summary>Called when a folder is opened or its trust changes: finds the repository that contains it.</summary>
    private async Task DetectRepositoryAsync()
    {
        var folder = Host.RootFolder;
        Git = null;
        Status = null;
        _panel?.Clear();
        _marks?.Clear();

        if (folder is not null && Host.IsTrusted(folder))
        {
            var root = await GitClient.FindRepositoryRootAsync(folder);
            if (!IsActive || Host.RootFolder != folder)
            {
                return; // another folder was opened meanwhile, or the plugin was turned off
            }

            Git = root is null ? null : new GitClient(root);
        }

        await RefreshPanelIfVisibleAsync();
        await RefreshHistoryIfOpenAsync();
    }

    internal Task RefreshPanelIfVisibleAsync()
    {
        // The tree asks git itself (it also needs the ignored files); the tab, when visible, passes on
        // the status it reads, so the tree follows stage/commit/switch made there at once.
        RefreshTreeMarks();
        _ = _gutter?.RefreshAsync();
        return _side?.IsVisible == true && _panel is { } panel ? panel.RefreshAsync() : Task.CompletedTask;
    }

    // ---------- History ----------

    internal async Task OpenHistoryAsync()
    {
        if (Git is null)
        {
            Host.SetStatus(L.T("git.notInRepository", "The folder is not in a git repository"));
            return;
        }

        _history ??= new HistoryView { Owner = this };
        Host.OpenView(HistoryKey, L.T("git.historyTitle", "Git History"), _history);
        await _history.LoadAsync();
    }

    /// <summary>Reloads the history if its tab is open (after commit, switch, pull...).</summary>
    internal Task RefreshHistoryIfOpenAsync() =>
        _history is { } history && _host?.IsViewOpen(HistoryKey) == true ? history.LoadAsync() : Task.CompletedTask;

    // ---------- Shared by the views ----------

    /// <summary>Opens a diff produced by git in a read-only editor tab.</summary>
    internal void OpenDiff(string key, string title, string gitPath, string diff)
    {
        if (Git is { } git)
        {
            Host.OpenDiff(key, title, git.FullPath(gitPath), diff);
        }
    }

    /// <summary>Shows the result of a git command and refreshes the Git tab and the history.</summary>
    internal async Task AfterGitChangeAsync(GitResult result, string successText)
    {
        if (_panel is { } panel)
        {
            await panel.RefreshAsync();
            panel.SetMessage(result.Success ? successText : result.Message);
        }

        if (result.Success && IsActive)
        {
            Host.SetStatus(successText);
        }

        await RefreshHistoryIfOpenAsync();
    }

    /// <summary>
    /// Stash, cherry-pick and the like change files on disk: unsaved edits would be left out or overwritten.
    /// Says so and returns false when something is unsaved.
    /// </summary>
    private bool AllSaved()
    {
        if (!Host.HasUnsavedFiles)
        {
            return true;
        }

        var text = L.T("git.saveFirstFiles", "Save the files first: this changes them on disk");
        _panel?.SetMessage(text);
        Host.SetStatus(text);
        return false;
    }

    /// <summary>After a command that rewrote files: the tab, the history and the open files follow.</summary>
    private async Task AfterFilesChangedAsync(GitResult result, string successText)
    {
        await AfterGitChangeAsync(result, successText);
        if (IsActive)
        {
            await Host.ReloadOpenFilesFromDiskAsync();
        }
    }

    // ---------- Stash ----------

    internal async Task StashAsync()
    {
        if (Git is not { } git || !AllSaved())
        {
            return;
        }

        if ((await git.GetStatusAsync()).Changes.Count == 0)
        {
            var nothing = L.T("git.stash.nothing", "Nothing to put aside: no changes");
            _panel?.SetMessage(nothing);
            Host.SetStatus(nothing);
            return;
        }

        var message = await new Atoll.Sdk.UI.InputDialog(L.T("git.stash.title", "Stash the Changes"),
                L.T("git.stash.prompt", "All changes, new files too, are put aside and the folder is left as in the last commit. A note to find them later (optional):"),
                "", L.T("git.stash.button", "Stash")) { AllowEmpty = true }
            .ShowDialog<string?>(Host.Window);
        if (message is null)
        {
            return; // cancelled
        }

        await AfterFilesChangedAsync(await git.StashAsync(message), L.T("git.stash.done", "Changes put aside. Bring them back from “Stash ▾”."));
    }

    internal async Task ApplyStashAsync(GitStash stash, bool drop)
    {
        if (Git is not { } git || !AllSaved())
        {
            return;
        }

        await AfterFilesChangedAsync(await git.ApplyStashAsync(stash.Ref, drop), L.T("git.stash.applied", "Changes brought back: {0}", stash.Message));
    }

    internal async Task DropStashAsync(GitStash stash)
    {
        if (Git is not { } git)
        {
            return;
        }

        var confirm = await new Atoll.Sdk.UI.ConfirmDialog(L.T("git.stash.dropTitle", "Delete the Saved Changes?"),
                L.T("git.stash.dropText", "“{0}” will be deleted and cannot be brought back.", stash.Message),
                saveText: L.T("git.stash.dropButton", "Delete"), discardText: null)
            .ShowDialog<Atoll.Sdk.UI.ConfirmResult>(Host.Window);
        if (confirm == Atoll.Sdk.UI.ConfirmResult.Save)
        {
            await AfterGitChangeAsync(await git.DropStashAsync(stash.Ref), L.T("git.stash.dropped", "Saved changes deleted"));
        }
    }

    // ---------- Comparing branches and cherry-pick ----------

    internal async Task OpenComparisonAsync(string branch)
    {
        if (Git is null)
        {
            return;
        }

        var view = new CompareView { Owner = this, Branch = branch };
        Host.OpenView($"git.compare:{branch}", L.T("git.compare.title", "Compare: {0}", branch), view);
        await view.LoadAsync();
    }

    /// <summary>Applies one commit of another branch on top of the current one, after asking.</summary>
    internal async Task CherryPickAsync(GitCommit commit)
    {
        if (Git is not { } git)
        {
            return;
        }

        if (commit.Parents.Count > 1)
        {
            Host.SetStatus(L.T("git.cherryPick.merge", "A merge commit cannot be cherry-picked here: pick the commits it brought instead"));
            return;
        }

        if (!AllSaved())
        {
            return;
        }

        var branch = Status?.Branch ?? (await git.GetStatusAsync()).Branch ?? "HEAD";
        var window = Host.Window;
        var confirm = await new Atoll.Sdk.UI.ConfirmDialog(L.T("git.cherryPick.title", "Cherry-pick the Commit?"),
                L.T("git.cherryPick.text", "Apply “{0}” ({1}) on top of the branch {2} as a new commit?", commit.Subject, commit.ShortHash, branch),
                saveText: L.T("git.cherryPick.button", "Cherry-pick"), discardText: null)
            .ShowDialog<Atoll.Sdk.UI.ConfirmResult>(window);
        if (confirm != Atoll.Sdk.UI.ConfirmResult.Save)
        {
            return;
        }

        var result = await git.CherryPickAsync(commit.Hash);
        if (result.Success)
        {
            await AfterFilesChangedAsync(result, L.T("git.cherryPick.done", "Commit {0} applied to {1}", commit.ShortHash, branch));
            return;
        }

        var status = await git.GetStatusAsync();
        if (!status.Changes.Any(c => c.IsConflict))
        {
            await AfterGitChangeAsync(result, ""); // an error: git's message goes to the Git tab
            Host.SetStatus(result.Message);
            return;
        }

        await Host.ReloadOpenFilesFromDiskAsync();
        var choice = await new Atoll.Sdk.UI.ConfirmDialog(L.T("git.cherryPick.conflictTitle", "The Cherry-pick Has Conflicts"),
                L.T("git.cherryPick.conflictText", "The commit touches lines that {0} changed too. Resolve the conflicts in the Git tab and continue, or undo the cherry-pick.", branch),
                saveText: L.T("git.cherryPick.resolve", "Resolve"), discardText: L.T("git.cherryPick.abort", "Undo the Cherry-pick"))
            .ShowDialog<Atoll.Sdk.UI.ConfirmResult>(window);
        if (choice == Atoll.Sdk.UI.ConfirmResult.Discard)
        {
            await AfterFilesChangedAsync(await git.AbortCherryPickAsync(), L.T("git.cherryPick.aborted", "Cherry-pick undone"));
            return;
        }

        Show();
        await AfterGitChangeAsync(result, "");
        _panel?.SetMessage(ResolveHint);
    }

    // ---------- Merge, rebase and an operation stopped on conflicts ----------

    /// <summary>The merge, rebase, cherry-pick or revert git is in the middle of (read with the status).</summary>
    internal GitOperation Operation { get; set; } = GitOperation.None;

    private static string ResolveHint =>
        L.T("git.operation.resolveHint", "Resolve the conflicts, mark the files resolved (✓) and click “Continue”.");

    /// <summary>Merges another branch into the current one, after asking.</summary>
    internal Task MergeBranchAsync(string branch) =>
        StartBranchOperationAsync(branch, rebase: false);

    /// <summary>Replays the current branch's own commits on top of another branch, after asking.</summary>
    internal Task RebaseOntoAsync(string branch) =>
        StartBranchOperationAsync(branch, rebase: true);

    private async Task StartBranchOperationAsync(string branch, bool rebase)
    {
        if (Git is not { } git || !AllSaved())
        {
            return;
        }

        var operation = await git.GetOperationAsync();
        if (operation.InProgress)
        {
            var busy = L.T("git.operation.busy", "Finish or undo what git is in the middle of first (the strip in the Git tab)");
            _panel?.SetMessage(busy);
            Host.SetStatus(busy);
            Show();
            return;
        }

        var status = await git.GetStatusAsync();
        var current = status.Branch ?? "HEAD";
        var changed = status.Changes.Count > 0;
        var text = rebase
            ? L.T("git.rebase.text", "Replay the commits of {0} that {1} does not have on top of {1}? The commits get new hashes: do it only with commits nobody else has yet.", current, branch)
            : L.T("git.merge.text", "Bring the commits of {0} into {1}?", branch, current);
        if (changed)
        {
            text += "\n\n" + L.T("git.operation.autoStash", "Uncommitted changes are put aside for the time of it and brought back after.");
        }

        var confirm = await new Atoll.Sdk.UI.ConfirmDialog(
                rebase ? L.T("git.rebase.title", "Rebase {0} onto {1}?", current, branch) : L.T("git.merge.title", "Merge {0} into {1}?", branch, current),
                text,
                saveText: rebase ? L.T("git.rebase.button", "Rebase") : L.T("git.merge.button", "Merge"), discardText: null)
            .ShowDialog<Atoll.Sdk.UI.ConfirmResult>(Host.Window);
        if (confirm != Atoll.Sdk.UI.ConfirmResult.Save)
        {
            return;
        }

        Host.SetStatus(rebase ? L.T("git.rebase.running", "Rebasing onto {0}…", branch) : L.T("git.merge.running", "Merging {0}…", branch));
        var result = rebase ? await git.RebaseAsync(branch, changed) : await git.MergeAsync(branch, changed);
        await AfterOperationStepAsync(result,
            rebase ? L.T("git.rebase.done", "{0} now goes on from {1}", current, branch) : L.T("git.merge.done", "{0} merged into {1}", branch, current));
    }

    /// <summary>"Continue": commits the resolved files and goes on (a merge may get the user's own message).</summary>
    internal async Task ContinueOperationAsync(string? message = null)
    {
        if (Git is not { } git || !AllSaved())
        {
            return;
        }

        var kind = (await git.GetOperationAsync()).Kind;
        if (kind == GitOperationKind.None)
        {
            await AfterGitChangeAsync(new GitResult(0, "", ""), "");
            return;
        }

        await AfterOperationStepAsync(await git.ContinueAsync(kind, message), DoneText(kind));
    }

    /// <summary>"Skip": drops the commit the operation stopped on and goes on with the rest.</summary>
    internal async Task SkipOperationAsync()
    {
        if (Git is not { } git || !AllSaved())
        {
            return;
        }

        var kind = (await git.GetOperationAsync()).Kind;
        if (kind != GitOperationKind.None)
        {
            await AfterOperationStepAsync(await git.SkipAsync(kind), DoneText(kind));
        }
    }

    /// <summary>"Undo": everything goes back to how it was before the operation, after asking.</summary>
    internal async Task AbortOperationAsync()
    {
        if (Git is not { } git || !AllSaved())
        {
            return;
        }

        var operation = await git.GetOperationAsync();
        if (!operation.InProgress)
        {
            return;
        }

        var confirm = await new Atoll.Sdk.UI.ConfirmDialog(L.T("git.operation.abortTitle", "Undo It?"),
                L.T("git.operation.abortText", "The branch and the files go back to how they were before it started. Conflicts you resolved are lost."),
                saveText: L.T("git.operation.abort", "Undo"), discardText: null)
            .ShowDialog<Atoll.Sdk.UI.ConfirmResult>(Host.Window);
        if (confirm == Atoll.Sdk.UI.ConfirmResult.Save)
        {
            await AfterFilesChangedAsync(await git.AbortAsync(operation.Kind), L.T("git.operation.aborted", "Undone: everything is as before"));
        }
    }

    private static string DoneText(GitOperationKind kind) => kind switch
    {
        GitOperationKind.Rebase => L.T("git.rebase.finished", "Rebase finished"),
        GitOperationKind.Merge => L.T("git.merge.finished", "Merge finished"),
        GitOperationKind.CherryPick => L.T("git.cherryPick.finished", "Cherry-pick finished"),
        GitOperationKind.Revert => L.T("git.revert.finished", "Revert finished"),
        _ => L.T("git.operation.finished", "Done"),
    };

    /// <summary>
    /// After a step that may stop on conflicts: done — the success text; stopped — the files are reloaded and the
    /// Git tab shows the strip with what to do; any other failure — git's own message.
    /// </summary>
    private async Task AfterOperationStepAsync(GitResult result, string successText)
    {
        var stopped = Git is { } git && (await git.GetOperationAsync()).InProgress;
        if (result.Success && !stopped)
        {
            await AfterFilesChangedAsync(result, successText);
            return;
        }

        if (IsActive)
        {
            await Host.ReloadOpenFilesFromDiskAsync();
        }

        await AfterGitChangeAsync(result, "");
        if (stopped && Status?.Changes.Any(c => c.IsConflict) == true)
        {
            Show();
            _panel?.SetMessage(ResolveHint);
            Host.SetStatus(L.T("git.operation.conflicts", "Conflicts: resolve them in the Git tab, then “Continue”"));
        }
        else if (!result.Success)
        {
            Host.SetStatus(result.Message.Split('\n')[0]);
        }
    }

    // ---------- Fetch / pull / push ----------

    internal async Task SyncAsync(string operation)
    {
        if (Git is not { } git || _syncBusy)
        {
            return;
        }

        if (operation == "pull" && Host.HasUnsavedFiles)
        {
            _panel?.SetMessage(L.T("git.saveFirst", "Save the files first: pull may change them on disk"));
            return;
        }

        _syncBusy = true;
        var (progress, done) = operation switch
        {
            "fetch" => (L.T("git.fetching", "Getting changes from the server (fetch)…"), L.T("git.fetched", "Fetch done")),
            "pull" => (L.T("git.pulling", "Pulling changes (pull)…"), L.T("git.pulled", "Pull done")),
            _ => (L.T("git.pushing", "Pushing commits (push)…"), L.T("git.pushed", "Push done")),
        };
        _panel?.SetMessage(progress);
        _history?.SetStatus(progress);

        try
        {
            GitResult result;
            if (operation == "fetch")
            {
                result = await git.FetchAsync();
            }
            else if (operation == "pull")
            {
                result = await git.PullAsync();
            }
            else
            {
                var status = Status ?? await git.GetStatusAsync();
                result = await git.PushAsync(status.Branch, status.Upstream is not null);
            }

            await AfterGitChangeAsync(result, done);
            _history?.SetStatus(result.Success ? done : result.Message);
            if (result.Success && operation == "pull" && IsActive)
            {
                await Host.ReloadOpenFilesFromDiskAsync();
            }
        }
        catch (OperationCanceledException)
        {
            _panel?.SetMessage(L.T("git.timeout", "The server did not answer within 10 minutes; the operation was stopped"));
        }
        finally
        {
            _syncBusy = false;
        }
    }
}
