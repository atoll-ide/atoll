using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GitPlugin.Core;
using Xunit;

namespace GitPlugin.Tests;

public class GitStatusParserTests
{
    [Fact]
    public void Parses_Branch_AheadBehind_AndAllEntryKinds()
    {
        var output = string.Join('\0',
            "# branch.oid 1234567890abcdef1234567890abcdef12345678",
            "# branch.head main",
            "# branch.upstream origin/main",
            "# branch.ab +2 -1",
            "1 M. N... 100644 100644 100644 aaaa bbbb src/App.cs",
            "1 .M N... 100644 100644 100644 aaaa bbbb docs/Read me.md",
            "2 R. N... 100644 100644 100644 aaaa bbbb R100 src/New.cs",
            "src/Old.cs",
            "u UU N... 100644 100644 100644 100644 aaaa bbbb cccc conflict.txt",
            "? новый файл.txt",
            "");

        var status = GitStatusParser.Parse(output);

        Assert.Equal("main", status.Branch);
        Assert.False(status.IsDetached);
        Assert.False(status.IsInitial);
        Assert.Equal("origin/main", status.Upstream);
        Assert.Equal(2, status.Ahead);
        Assert.Equal(1, status.Behind);
        Assert.Equal(5, status.Changes.Count);

        var staged = status.Changes[0];
        Assert.Equal("src/App.cs", staged.Path);
        Assert.True(staged.HasStagedChange);
        Assert.False(staged.HasUnstagedChange);

        var unstaged = status.Changes[1];
        Assert.Equal("docs/Read me.md", unstaged.Path);
        Assert.False(unstaged.HasStagedChange);
        Assert.True(unstaged.HasUnstagedChange);

        var renamed = status.Changes[2];
        Assert.Equal("src/New.cs", renamed.Path);
        Assert.Equal("src/Old.cs", renamed.OriginalPath);
        Assert.Equal('R', renamed.Index);

        Assert.True(status.Changes[3].IsConflict);

        var untracked = status.Changes[4];
        Assert.Equal("новый файл.txt", untracked.Path);
        Assert.True(untracked.IsUntracked);
        Assert.True(untracked.HasUnstagedChange);
    }

    [Fact]
    public void Parses_InitialRepository_AndDetachedHead()
    {
        var initial = GitStatusParser.Parse("# branch.oid (initial)\0# branch.head main\0");
        Assert.True(initial.IsInitial);
        Assert.Equal("main", initial.Branch);

        var detached = GitStatusParser.Parse("# branch.oid abc\0# branch.head (detached)\0");
        Assert.True(detached.IsDetached);
        Assert.Null(detached.Branch);
    }
}

/// <summary>Runs the real git on a temporary repository. Does nothing if git is not installed.</summary>
public sealed class GitClientTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-git-{Guid.NewGuid():N}");

    public GitClientTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        // git makes some files read-only; clear the flag so the folder can be deleted.
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Status_Stage_Unstage_Commit_Diff()
    {
        var client = new GitClient(_dir);
        GitResult init;
        try
        {
            init = await client.RunAsync(new[] { "init", "-q", "-b", "main" });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return; // git is not installed on this machine
        }

        Assert.True(init.Success, init.Message);
        await client.RunAsync(new[] { "config", "user.name", "Test" });
        await client.RunAsync(new[] { "config", "user.email", "test@example.com" });
        await client.RunAsync(new[] { "config", "core.autocrlf", "false" });

        Assert.Equal(Path.GetFullPath(_dir).TrimEnd(Path.DirectorySeparatorChar),
            (await GitClient.FindRepositoryRootAsync(_dir))?.TrimEnd(Path.DirectorySeparatorChar),
            ignoreCase: true);

        await File.WriteAllTextAsync(Path.Combine(_dir, "привет.txt"), "one\n");
        var status = await client.GetStatusAsync();
        Assert.True(status.IsInitial);
        var change = Assert.Single(status.Changes);
        Assert.Equal("привет.txt", change.Path);
        Assert.True(change.IsUntracked);
        Assert.Contains("+one", await client.GetDiffAsync(change, staged: false));

        Assert.True((await client.StageAsync(new[] { change.Path })).Success);
        Assert.True((await client.GetStatusAsync()).Changes.Single().HasStagedChange);

        Assert.True((await client.UnstageAsync(new[] { change.Path }, isInitial: true)).Success);
        Assert.True((await client.GetStatusAsync()).Changes.Single().IsUntracked);

        await client.StageAllAsync();
        var commit = await client.CommitAsync("Первый коммит\n\nс \"кавычками\"");
        Assert.True(commit.Success, commit.Message);

        status = await client.GetStatusAsync();
        Assert.False(status.IsInitial);
        Assert.Empty(status.Changes);

        var log = await client.RunAsync(new[] { "log", "-1", "--format=%B" });
        Assert.Equal("Первый коммит\n\nс \"кавычками\"", log.Output.Trim());

        await File.WriteAllTextAsync(Path.Combine(_dir, "привет.txt"), "one\ntwo\n");
        change = (await client.GetStatusAsync()).Changes.Single();
        Assert.Equal('M', change.WorkTree);
        Assert.Contains("+two", await client.GetDiffAsync(change, staged: false));

        await client.StageAsync(new[] { change.Path });
        Assert.True((await client.UnstageAsync(new[] { change.Path }, isInitial: false)).Success);
        Assert.False((await client.GetStatusAsync()).Changes.Single().HasStagedChange);
    }
}

/// <summary>docs/SECURITY.md, S1: a repository's own config must not run programs when the IDE looks at it.</summary>
public sealed class GitUntrustedConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-git-evil-{Guid.NewGuid():N}");

    public GitUntrustedConfigTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Fsmonitor_and_an_external_diff_of_the_repository_do_not_run()
    {
        var client = new GitClient(_dir);
        try
        {
            await client.RunAsync(new[] { "init", "-q", "-b", "main" });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return; // git is not installed on this machine
        }

        await client.RunAsync(new[] { "config", "user.name", "Test" });
        await client.RunAsync(new[] { "config", "user.email", "test@example.com" });
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "one\n");
        await client.RunAsync(new[] { "add", "a.txt" });
        await client.RunAsync(new[] { "commit", "-q", "-m", "first" });
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "two\n");

        // What a downloaded archive's .git/config could say.
        await client.RunAsync(new[] { "config", "core.fsmonitor", "echo fsmonitor > ran-fsmonitor.txt; false" });
        await client.RunAsync(new[] { "config", "diff.external", "sh -c 'echo diff > ran-diff.txt'" });

        var status = await client.GetStatusAsync();
        var diff = await client.GetDiffAsync(status.Changes.Single(), staged: false);

        Assert.False(File.Exists(Path.Combine(_dir, "ran-fsmonitor.txt")), "core.fsmonitor of the repository ran");
        Assert.False(File.Exists(Path.Combine(_dir, "ran-diff.txt")), "diff.external of the repository ran");
        Assert.Contains("+two", diff);
    }
}
