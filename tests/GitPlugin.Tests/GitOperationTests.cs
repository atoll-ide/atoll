using GitPlugin.Core;

namespace GitPlugin.Tests;

/// <summary>Which operation git is in the middle of: real stopped merges, rebases, cherry-picks and reverts, and git's files by hand.</summary>
public sealed class GitOperationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-git-{Guid.NewGuid():N}");

    public GitOperationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_dir, recursive: true);
    }

    private string Repo => Path.Combine(_dir, "repo");

    /// <summary>main: a.txt "base"; feature (from it): a.txt "feature" and b.txt, c.txt in their own commits; main then: a.txt "main".</summary>
    private async Task<GitClient?> DivergedAsync()
    {
        Directory.CreateDirectory(Repo);
        var git = new GitClient(Repo);
        try
        {
            if (!(await git.RunAsync(new[] { "init", "-q", "-b", "main" })).Success)
            {
                return null;
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null; // git is not installed on this machine
        }

        await git.RunAsync(new[] { "config", "user.name", "Test" });
        await git.RunAsync(new[] { "config", "user.email", "test@example.com" });
        await git.RunAsync(new[] { "config", "core.autocrlf", "false" });
        // An editor the IDE must never start: it would fail the command (a real one would hang it). Not hidden by
        // the environment the tests run in (some tools set GIT_EDITOR=true for their own git).
        Environment.SetEnvironmentVariable("GIT_EDITOR", null);
        Environment.SetEnvironmentVariable("GIT_SEQUENCE_EDITOR", null);
        await git.RunAsync(new[] { "config", "core.editor", "false" });
        await Commit(git, "a.txt", "base\n", "base");
        await git.RunAsync(new[] { "switch", "-q", "-c", "feature" });
        await Commit(git, "a.txt", "feature\n", "feature edits a");
        await Commit(git, "b.txt", "b\n", "feature adds b");
        await Commit(git, "c.txt", "c\n", "feature adds c");
        await git.RunAsync(new[] { "switch", "-q", "main" });
        await Commit(git, "a.txt", "main\n", "main edits a");
        return git;
    }

    private async Task Commit(GitClient git, string name, string text, string message)
    {
        await File.WriteAllTextAsync(Path.Combine(Repo, name), text);
        await git.StageAllAsync();
        Assert.True((await git.CommitAsync(message)).Success);
    }

    [Fact]
    public async Task Nothing_in_progress_in_a_clean_repository()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        var operation = await git.GetOperationAsync();
        Assert.Same(GitOperation.None, operation);
        Assert.False(operation.InProgress);
    }

    [Fact]
    public async Task Rebase_stopped_on_a_conflict_names_the_branches_the_step_and_the_commit()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        await git.RunAsync(new[] { "switch", "-q", "feature" });
        Assert.False((await git.RunAsync(new[] { "rebase", "main" })).Success);

        var operation = await git.GetOperationAsync();
        Assert.Equal(GitOperationKind.Rebase, operation.Kind);
        Assert.Equal("feature", operation.Branch);
        Assert.Equal("main", operation.Target);
        Assert.Equal(1, operation.Step);
        Assert.Equal(3, operation.Total);
        Assert.Equal("feature edits a", operation.Subject);
        Assert.True(operation.CanSkip);

        Assert.True((await git.RunAsync(new[] { "rebase", "--abort" })).Success);
        Assert.False((await git.GetOperationAsync()).InProgress);
    }

    [Fact]
    public async Task Merge_stopped_on_a_conflict_names_the_merged_branch()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        Assert.False((await git.RunAsync(new[] { "merge", "feature" })).Success);

        var operation = await git.GetOperationAsync();
        Assert.Equal(GitOperationKind.Merge, operation.Kind);
        Assert.Equal("feature", operation.Target);
        Assert.False(operation.CanSkip);
    }

    [Fact]
    public async Task Cherry_pick_of_one_commit_is_one_of_one_and_cannot_be_skipped()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        Assert.False((await git.CherryPickAsync("feature~2")).Success);

        var operation = await git.GetOperationAsync();
        Assert.Equal(GitOperationKind.CherryPick, operation.Kind);
        Assert.Equal("feature edits a", operation.Subject);
        Assert.Equal(operation.Commit, operation.Target);
        Assert.Equal(1, operation.Remaining);
        Assert.False(operation.CanSkip);
    }

    [Fact]
    public async Task Cherry_pick_of_several_commits_counts_them()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        // b, then a (conflict), then c: stops on the second of three, two left with it.
        Assert.False((await git.RunAsync(new[] { "cherry-pick", "feature~1", "feature~2", "feature" })).Success);

        var operation = await git.GetOperationAsync();
        Assert.Equal(GitOperationKind.CherryPick, operation.Kind);
        Assert.Equal("feature edits a", operation.Subject);
        Assert.Equal(2, operation.Remaining);
        Assert.True(operation.CanSkip);
    }

    [Fact]
    public async Task Revert_stopped_on_a_conflict()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        // Reverting "base" on main conflicts with "main edits a".
        Assert.False((await git.RunAsync(new[] { "revert", "--no-edit", "main~1" })).Success);

        var operation = await git.GetOperationAsync();
        Assert.Equal(GitOperationKind.Revert, operation.Kind);
        Assert.Equal("base", operation.Subject);
    }

    [Fact]
    public async Task A_worktree_has_its_own_operation()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        var other = Path.Combine(_dir, "other");
        Assert.True((await git.RunAsync(new[] { "worktree", "add", "-q", other, "feature" })).Success);
        var worktree = new GitClient(other);
        Assert.False((await worktree.RunAsync(new[] { "rebase", "main" })).Success);

        Assert.Equal(GitOperationKind.Rebase, (await worktree.GetOperationAsync()).Kind);
        Assert.False((await git.GetOperationAsync()).InProgress);
    }

    // ---------- Merge, rebase, continue, skip, abort ----------

    private string Text(string name) => File.ReadAllText(Path.Combine(Repo, name));

    private async Task<string> Log(GitClient git, string range = "HEAD") =>
        (await git.RunAsync(new[] { "log", "--format=%s", range })).Output.Trim().Replace("\r", "");

    private async Task<string> Head(GitClient git, string rev = "HEAD") =>
        (await git.RunAsync(new[] { "rev-parse", rev })).Output.Trim();

    /// <summary>Resolves a.txt the way the user would: their text, then ✓ (git add).</summary>
    private async Task Resolve(GitClient git, string text)
    {
        await File.WriteAllTextAsync(Path.Combine(Repo, "a.txt"), text);
        Assert.True((await git.StageAsync(new[] { "a.txt" })).Success);
    }

    [Fact]
    public async Task Rebase_without_conflicts_puts_the_branch_on_top()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        await git.RunAsync(new[] { "switch", "-q", "-c", "side", "main~1" });
        await Commit(git, "d.txt", "d\n", "side adds d");

        Assert.True((await git.RebaseAsync("main")).Success);
        Assert.Equal("side adds d\nmain edits a\nbase", await Log(git));
        Assert.False((await git.GetOperationAsync()).InProgress);
    }

    [Fact(Timeout = 120_000)]
    public async Task Rebase_continues_after_the_conflict_is_resolved_and_keeps_the_messages()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        await git.RunAsync(new[] { "switch", "-q", "feature" });
        Assert.False((await git.RebaseAsync("main")).Success);

        // Not resolved yet: continue refuses and the rebase waits.
        Assert.False((await git.ContinueAsync(GitOperationKind.Rebase)).Success);
        Assert.Equal(GitOperationKind.Rebase, (await git.GetOperationAsync()).Kind);

        await Resolve(git, "main and feature\n");
        var result = await git.ContinueAsync(GitOperationKind.Rebase);
        Assert.True(result.Success, result.Message);

        Assert.False((await git.GetOperationAsync()).InProgress);
        Assert.Equal("feature adds c\nfeature adds b\nfeature edits a\nmain edits a\nbase", await Log(git));
        Assert.Equal("main and feature\n", Text("a.txt"));
        Assert.Equal("feature", (await git.GetStatusAsync()).Branch);
    }

    [Fact(Timeout = 120_000)]
    public async Task Rebase_skip_drops_the_stopped_commit()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        await git.RunAsync(new[] { "switch", "-q", "feature" });
        Assert.False((await git.RebaseAsync("main")).Success);

        Assert.True((await git.SkipAsync(GitOperationKind.Rebase)).Success);
        Assert.False((await git.GetOperationAsync()).InProgress);
        Assert.Equal("feature adds c\nfeature adds b\nmain edits a\nbase", await Log(git));
        Assert.Equal("main\n", Text("a.txt"));
    }

    [Fact]
    public async Task Rebase_abort_brings_the_branch_back()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        await git.RunAsync(new[] { "switch", "-q", "feature" });
        var before = await Head(git);
        Assert.False((await git.RebaseAsync("main")).Success);

        Assert.True((await git.AbortAsync(GitOperationKind.Rebase)).Success);
        Assert.False((await git.GetOperationAsync()).InProgress);
        Assert.Equal(before, await Head(git));
        Assert.Equal("feature\n", Text("a.txt"));
    }

    [Fact]
    public async Task Rebase_with_uncommitted_changes_needs_auto_stash()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        await git.RunAsync(new[] { "switch", "-q", "-c", "side", "main~1" });
        await Commit(git, "d.txt", "d\n", "side adds d");
        await File.WriteAllTextAsync(Path.Combine(Repo, "d.txt"), "d, not committed\n");

        Assert.False((await git.RebaseAsync("main")).Success); // "You have unstaged changes"
        Assert.True((await git.RebaseAsync("main", autoStash: true)).Success);
        Assert.Equal("side adds d\nmain edits a\nbase", await Log(git));
        Assert.Equal("d, not committed\n", Text("d.txt"));
    }

    [Fact(Timeout = 120_000)]
    public async Task Merge_continues_with_gits_message_after_the_conflict()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        Assert.False((await git.MergeAsync("feature")).Success);
        await Resolve(git, "both\n");

        var result = await git.ContinueAsync(GitOperationKind.Merge);
        Assert.True(result.Success, result.Message);
        Assert.False((await git.GetOperationAsync()).InProgress);
        Assert.Equal("Merge branch 'feature'", (await Log(git, "-1")).Split('\n')[0]);
        Assert.Equal(await Head(git, "feature"), await Head(git, "HEAD^2"));
    }

    [Fact(Timeout = 120_000)]
    public async Task Merge_commit_can_get_the_users_message()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        Assert.False((await git.MergeAsync("feature")).Success);
        await Resolve(git, "both\n");

        Assert.True((await git.ContinueAsync(GitOperationKind.Merge, "Bring the feature in\n\nKept both texts.")).Success);
        Assert.Equal("Bring the feature in", (await Log(git, "-1")).Split('\n')[0]);
        Assert.Equal(await Head(git, "feature"), await Head(git, "HEAD^2"));
    }

    [Fact(Timeout = 120_000)]
    public async Task Merge_with_auto_stash_brings_the_changes_back_after_the_merge_commit()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        await Commit(git, "d.txt", "d\n", "main adds d");
        await File.WriteAllTextAsync(Path.Combine(Repo, "d.txt"), "d, not committed\n");

        Assert.False((await git.MergeAsync("feature", autoStash: true)).Success);
        Assert.Equal("d\n", Text("d.txt")); // put aside for the time of the merge
        Assert.Equal("Merge branch 'feature'", await git.GetMergeMessageAsync()); // the "#" lines are left out

        await Resolve(git, "both\n");
        Assert.True((await git.CommitAsync("Merge branch 'feature'")).Success); // the panel's commit box
        Assert.Equal("d, not committed\n", Text("d.txt"));
        Assert.False((await git.GetOperationAsync()).InProgress);
    }

    [Fact]
    public async Task Merge_without_conflicts_and_merge_abort()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        await git.RunAsync(new[] { "switch", "-q", "-c", "side", "main" });
        await Commit(git, "d.txt", "d\n", "side adds d");
        await git.RunAsync(new[] { "switch", "-q", "main" });
        Assert.True((await git.MergeAsync("side")).Success); // fast-forward
        Assert.Equal(await Head(git, "side"), await Head(git));

        var before = await Head(git);
        Assert.False((await git.MergeAsync("feature")).Success);
        Assert.True((await git.AbortAsync(GitOperationKind.Merge)).Success);
        Assert.Equal(before, await Head(git));
        Assert.False((await git.GetOperationAsync()).InProgress);
        Assert.False((await git.SkipAsync(GitOperationKind.Merge)).Success);
    }

    [Fact(Timeout = 120_000)]
    public async Task Cherry_pick_of_several_commits_continues_with_the_rest()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        Assert.False((await git.RunAsync(new[] { "cherry-pick", "feature~1", "feature~2", "feature" })).Success);
        await Resolve(git, "both\n");

        var result = await git.ContinueAsync(GitOperationKind.CherryPick);
        Assert.True(result.Success, result.Message);
        Assert.False((await git.GetOperationAsync()).InProgress);
        Assert.Equal("feature adds c\nfeature edits a\nfeature adds b\nmain edits a\nbase", await Log(git));
    }

    [Fact(Timeout = 120_000)]
    public async Task Revert_continues_after_the_conflict()
    {
        if (await DivergedAsync() is not { } git)
        {
            return;
        }

        Assert.False((await git.RunAsync(new[] { "revert", "--no-edit", "main~1" })).Success);
        Assert.True((await git.RunAsync(new[] { "rm", "-q", "a.txt" })).Success); // the revert of "base" deletes it

        var result = await git.ContinueAsync(GitOperationKind.Revert);
        Assert.True(result.Success, result.Message);
        Assert.Equal("Revert \"base\"", (await Log(git, "-1")).Split('\n')[0]);
    }

    // ---------- git's files by hand ----------

    private string GitDir(params (string Path, string Text)[] files)
    {
        var dir = Path.Combine(_dir, "gitdir");
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(dir, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Rebase_of_a_detached_head()
    {
        var operation = GitOperationReader.Read(GitDir(
            ("rebase-merge/head-name", "detached HEAD\n"),
            ("rebase-merge/onto", "abc123\n"),
            ("rebase-merge/msgnum", "4\n"),
            ("rebase-merge/end", "7\n"),
            ("rebase-merge/stopped-sha", "def456\n"),
            ("MERGE_MSG", "message\n")));

        Assert.Equal(GitOperationKind.Rebase, operation.Kind);
        Assert.Null(operation.Branch);
        Assert.Equal("abc123", operation.Target);
        Assert.Equal("def456", operation.Commit);
        Assert.Equal((4, 7), (operation.Step, operation.Total));
    }

    [Fact]
    public void Old_rebase_and_git_am_share_a_folder()
    {
        var rebase = GitOperationReader.Read(GitDir(
            ("rebase-apply/rebasing", ""),
            ("rebase-apply/head-name", "refs/heads/topic\n"),
            ("rebase-apply/next", "2\n"),
            ("rebase-apply/last", "5\n")));
        Assert.Equal(GitOperationKind.Rebase, rebase.Kind);
        Assert.Equal("topic", rebase.Branch);
        Assert.Equal((2, 5), (rebase.Step, rebase.Total));

        File.Delete(Path.Combine(_dir, "gitdir", "rebase-apply", "rebasing"));
        File.WriteAllText(Path.Combine(_dir, "gitdir", "rebase-apply", "applying"), "");
        var am = GitOperationReader.Read(Path.Combine(_dir, "gitdir"));
        Assert.Equal(GitOperationKind.ApplyMailbox, am.Kind);
        Assert.True(am.CanSkip);
    }

    [Fact]
    public void Empty_or_unreadable_files_mean_nothing()
    {
        Assert.Same(GitOperation.None, GitOperationReader.Read(GitDir(("MERGE_HEAD", "\n"), ("HEAD", "ref: refs/heads/main\n"))));
        Assert.Same(GitOperation.None, GitOperationReader.Read(Path.Combine(_dir, "missing")));
    }
}
