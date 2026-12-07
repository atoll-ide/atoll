using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GitPlugin.Core;
using Xunit;

namespace GitPlugin.Tests;

public class GitHistoryParserTests
{
    [Fact]
    public void ParseRefs_RecognizesHeadBranchTagsAndRemotes()
    {
        var refs = GitHistoryParser.ParseRefs(
            "HEAD -> refs/heads/main, tag: refs/tags/v1, refs/remotes/origin/main, refs/remotes/origin/HEAD, refs/heads/feature/x");

        Assert.Equal(new[] { "main", "feature/x", "origin/main", "v1" }, refs.Select(r => r.Name));
        Assert.True(refs[0].IsHead);
        Assert.Equal(GitRefKind.LocalBranch, refs[1].Kind);
        Assert.Equal(GitRefKind.RemoteBranch, refs[2].Kind);
        Assert.Equal(GitRefKind.Tag, refs[3].Kind);
    }

    [Fact]
    public void ParseRefs_DetachedHead()
    {
        var head = Assert.Single(GitHistoryParser.ParseRefs("HEAD"));
        Assert.Equal(GitRefKind.Head, head.Kind);
    }

    [Fact]
    public void ParseLog_ReadsParentsAndSubjects()
    {
        var output =
            "aaa\u001fbbb ccc\u001fIvan\u001f1700000000\u001fHEAD -> refs/heads/main\u001fMerge branch 'f'\u001e\n" +
            "ccc\u001fbbb\u001fIvan\u001f1700000000\u001f\u001fРабота в ветке\u001e\n" +
            "bbb\u001f\u001fIvan\u001f1600000000\u001f\u001fFirst | with pipe\u001e\n";

        var commits = GitHistoryParser.ParseLog(output);

        Assert.Equal(3, commits.Count);
        Assert.Equal(new[] { "bbb", "ccc" }, commits[0].Parents);
        Assert.True(commits[0].IsHead);
        Assert.Equal("Работа в ветке", commits[1].Subject);
        Assert.Empty(commits[2].Parents);
        Assert.Equal("First | with pipe", commits[2].Subject);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1600000000), commits[2].Time);
    }

    [Fact]
    public void ParseBranches_ReadsTrackingAndSkipsRemoteHead()
    {
        var output = string.Join('\n',
            "refs/heads/feature\u001ffeature\u001ff637281\u001f\u001f\u001f \u001f1700000000",
            "refs/heads/main\u001fmain\u001f6c44358\u001forigin/main\u001fahead 3, behind 1\u001f*\u001f1700000000",
            "refs/heads/old\u001fold\u001f1111111\u001forigin/old\u001fgone\u001f \u001f1600000000",
            "refs/remotes/origin/HEAD\u001forigin\u001f87c3e06\u001f\u001f\u001f \u001f1700000000",
            "refs/remotes/origin/main\u001forigin/main\u001f87c3e06\u001f\u001f\u001f \u001f1700000000");

        var branches = GitHistoryParser.ParseBranches(output);

        Assert.Equal(new[] { "feature", "main", "old", "origin/main" }, branches.Select(b => b.Name));
        var main = branches[1];
        Assert.True(main.IsCurrent);
        Assert.Equal("origin/main", main.Upstream);
        Assert.Equal(3, main.Ahead);
        Assert.Equal(1, main.Behind);
        Assert.True(branches[2].UpstreamGone);
        Assert.True(branches[3].IsRemote);
    }

    [Fact]
    public void ParseNameStatus_HandlesRenames()
    {
        var files = GitHistoryParser.ParseNameStatus("M\0src/a.cs\0R087\0old name.txt\0new name.txt\0A\0b.txt\0");

        Assert.Equal(3, files.Count);
        Assert.Equal(new GitCommitFile('M', "src/a.cs", null), files[0]);
        Assert.Equal(new GitCommitFile('R', "new name.txt", "old name.txt"), files[1]);
        Assert.Equal('A', files[2].Status);
    }
}

public class CommitGraphTests
{
    private static GitCommit C(string hash, params string[] parents) =>
        new(hash, parents, "a", DateTimeOffset.UnixEpoch, Array.Empty<GitRef>(), hash);

    [Fact]
    public void LinearHistory_IsOneStraightLane()
    {
        var rows = CommitGraph.Layout(new[] { C("3", "2"), C("2", "1"), C("1") });

        Assert.All(rows, r => Assert.Equal(0, r.NodeLane));
        Assert.All(rows, r => Assert.Equal(1, r.LaneCount));
    }

    [Fact]
    public void Merge_MainStaysLeft_BranchGoesRight_AndJoinsAtBase()
    {
        // M merges F into A; both come from S.
        var rows = CommitGraph.Layout(new[] { C("M", "A", "F"), C("F", "S"), C("A", "S"), C("S", "R"), C("R") });

        Assert.Equal(0, rows[0].NodeLane); // merge commit
        Assert.Contains(rows[0].Segments, s => s.FromLane == 0 && s.ToLane == 1 && s.ToY == GraphY.Bottom);
        Assert.Equal(1, rows[1].NodeLane); // feature commit on the right
        Assert.Equal(0, rows[2].NodeLane); // main work stays left
        Assert.Equal(0, rows[3].NodeLane); // merge base on the left...
        Assert.Contains(rows[3].Segments, s => s.FromLane == 1 && s.FromY == GraphY.Top && s.ToLane == 0); // ...the branch joins it
        Assert.Equal(0, rows[4].NodeLane);
    }

    [Fact]
    public void TwoBranchTips_GetDifferentLanesAndColors()
    {
        var rows = CommitGraph.Layout(new[] { C("F2", "F1"), C("M2", "M1"), C("F1", "M1"), C("M1") });

        Assert.Equal(0, rows[0].NodeLane);
        Assert.Equal(1, rows[1].NodeLane);
        Assert.NotEqual(rows[0].NodeColor, rows[1].NodeColor);
        Assert.Equal(0, rows[3].NodeLane);
    }
}

/// <summary>Branches and history on a real temporary repository. Does nothing if git is not installed.</summary>
public sealed class GitBranchesIntegrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-git-{Guid.NewGuid():N}");

    public GitBranchesIntegrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Branches_History_And_CommitDetails()
    {
        var git = new GitClient(_dir);
        try
        {
            await git.RunAsync(new[] { "init", "-q", "-b", "main" });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return;
        }

        await git.RunAsync(new[] { "config", "user.name", "Test" });
        await git.RunAsync(new[] { "config", "user.email", "test@example.com" });
        await git.RunAsync(new[] { "config", "core.autocrlf", "false" });

        Assert.Empty(await git.GetLogAsync(allBranches: true)); // no commits yet

        await File.WriteAllTextAsync(Path.Combine(_dir, "a.txt"), "1\n");
        await git.StageAllAsync();
        await git.CommitAsync("first");

        Assert.True((await git.CreateBranchAsync("feature")).Success);
        await File.WriteAllTextAsync(Path.Combine(_dir, "b.txt"), "b\n");
        await git.StageAllAsync();
        await git.CommitAsync("feature work");

        Assert.True((await git.SwitchAsync("main")).Success);
        var merge = await git.RunAsync(new[] { "merge", "--no-ff", "--no-edit", "feature" });
        Assert.True(merge.Success, merge.Message);

        var branches = await git.GetBranchesAsync();
        Assert.Contains(branches, b => b.Name == "main" && b.IsCurrent);
        Assert.Contains(branches, b => b.Name == "feature" && !b.IsCurrent);

        var log = await git.GetLogAsync(allBranches: true);
        Assert.Equal(3, log.Count);
        Assert.Equal(2, log[0].Parents.Count); // merge commit on top
        Assert.True(log[0].IsHead);

        var rows = CommitGraph.Layout(log);
        Assert.Equal(3, rows.Count);

        var details = await git.GetCommitDetailsAsync(log[0].Hash);
        var file = Assert.Single(details.Files);
        Assert.Equal("b.txt", file.Path);
        Assert.Contains("+b", await git.GetCommitFileDiffAsync(details, file));

        var root = await git.GetCommitDetailsAsync(log[^1].Hash);
        Assert.Equal("a.txt", Assert.Single(root.Files).Path);
        Assert.Contains("+1", await git.GetCommitFileDiffAsync(root, root.Files[0]));

        Assert.True((await git.RenameBranchAsync("feature", "done")).Success);
        Assert.True((await git.DeleteBranchAsync("done", force: false)).Success); // merged: deletes without force

        var push = await git.PushAsync("main", hasUpstream: false);
        Assert.False(push.Success); // no remote configured
    }
}
