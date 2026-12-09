using GitPlugin.Core;

namespace GitPlugin.Tests;

/// <summary>Stash, comparing branches and cherry-pick on a real repository in a temporary folder.</summary>
public sealed class StashCompareTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-git-{Guid.NewGuid():N}");

    public StashCompareTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_dir, recursive: true);
    }

    private async Task<GitClient?> RepoAsync()
    {
        var client = new GitClient(_dir);
        try
        {
            if (!(await client.RunAsync(new[] { "init", "-q", "-b", "main" })).Success)
            {
                return null;
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null; // git is not installed on this machine
        }

        await client.RunAsync(new[] { "config", "user.name", "Test" });
        await client.RunAsync(new[] { "config", "user.email", "test@example.com" });
        await client.RunAsync(new[] { "config", "core.autocrlf", "false" });
        await Write("a.txt", "one\n");
        await client.StageAllAsync();
        await client.CommitAsync("first");
        return client;
    }

    private Task Write(string name, string text) => File.WriteAllTextAsync(Path.Combine(_dir, name), text);

    private string Read(string name) => File.ReadAllText(Path.Combine(_dir, name));

    [Fact]
    public async Task Stash_puts_changes_aside_with_new_files_and_brings_them_back()
    {
        if (await RepoAsync() is not { } git)
        {
            return;
        }

        await Write("a.txt", "one\ntwo\n");
        await Write("new.txt", "fresh\n");
        Assert.True((await git.StashAsync("my work")).Success);

        Assert.Empty((await git.GetStatusAsync()).Changes); // the new file went too (--include-untracked)
        var stash = Assert.Single(await git.GetStashesAsync());
        Assert.Equal("stash@{0}", stash.Ref);
        Assert.Contains("my work", stash.Message);
        Assert.Contains("+two", await git.GetStashDiffAsync(stash.Ref));

        Assert.True((await git.ApplyStashAsync(stash.Ref, drop: false)).Success);
        Assert.Equal("one\ntwo\n", Read("a.txt"));
        Assert.Single(await git.GetStashesAsync()); // apply keeps it

        await git.RunAsync(new[] { "checkout", "--", "a.txt" });
        File.Delete(Path.Combine(_dir, "new.txt"));
        Assert.True((await git.ApplyStashAsync(stash.Ref, drop: true)).Success);
        Assert.Equal("fresh\n", Read("new.txt"));
        Assert.Empty(await git.GetStashesAsync()); // pop removes it
    }

    [Fact]
    public async Task Dropped_stash_is_gone()
    {
        if (await RepoAsync() is not { } git)
        {
            return;
        }

        await Write("a.txt", "changed\n");
        await git.StashAsync(null);
        Assert.True((await git.DropStashAsync("stash@{0}")).Success);
        Assert.Empty(await git.GetStashesAsync());
        Assert.Equal("one\n", Read("a.txt"));
    }

    [Fact]
    public async Task Comparing_with_a_branch_counts_commits_both_ways_and_lists_the_files()
    {
        if (await RepoAsync() is not { } git)
        {
            return;
        }

        await git.CreateBranchAsync("feature");
        await Write("b.txt", "feature file\n");
        await git.StageAllAsync();
        await git.CommitAsync("add b");
        await Write("a.txt", "one\nfeature\n");
        await git.StageAllAsync();
        await git.CommitAsync("change a");

        await git.SwitchAsync("main");
        await Write("c.txt", "main only\n");
        await git.StageAllAsync();
        await git.CommitAsync("add c");

        var comparison = await git.CompareWithAsync("feature");
        Assert.Equal(1, comparison.Ahead);
        Assert.Equal(2, comparison.Behind);
        Assert.Equal(["change a", "add b"], comparison.Incoming.Select(c => c.Subject));
        Assert.Equal(["a.txt", "b.txt", "c.txt"], comparison.Files.Select(f => f.Path).Order());

        var file = comparison.Files.Single(f => f.Path == "a.txt");
        Assert.Contains("+feature", await git.GetBranchFileDiffAsync("feature", file));
    }

    [Fact]
    public async Task Cherry_pick_brings_one_commit_onto_the_current_branch()
    {
        if (await RepoAsync() is not { } git)
        {
            return;
        }

        await git.CreateBranchAsync("feature");
        await Write("b.txt", "picked\n");
        await git.StageAllAsync();
        await git.CommitAsync("add b");
        var hash = (await git.RunAsync(new[] { "rev-parse", "HEAD" })).Output.Trim();
        await Write("c.txt", "not picked\n");
        await git.StageAllAsync();
        await git.CommitAsync("add c");

        await git.SwitchAsync("main");
        Assert.True((await git.CherryPickAsync(hash)).Success);
        Assert.Equal("picked\n", Read("b.txt"));
        Assert.False(File.Exists(Path.Combine(_dir, "c.txt")));
    }

    [Fact]
    public async Task Cherry_pick_stopped_on_a_conflict_can_be_undone()
    {
        if (await RepoAsync() is not { } git)
        {
            return;
        }

        await git.CreateBranchAsync("feature");
        await Write("a.txt", "feature\n");
        await git.StageAllAsync();
        await git.CommitAsync("feature edit");
        var hash = (await git.RunAsync(new[] { "rev-parse", "HEAD" })).Output.Trim();

        await git.SwitchAsync("main");
        await Write("a.txt", "main\n");
        await git.StageAllAsync();
        await git.CommitAsync("main edit");

        Assert.False((await git.CherryPickAsync(hash)).Success);
        Assert.Contains((await git.GetStatusAsync()).Changes, c => c.IsConflict);

        Assert.True((await git.AbortCherryPickAsync()).Success);
        Assert.Empty((await git.GetStatusAsync()).Changes);
        Assert.Equal("main\n", Read("a.txt"));
    }
}
