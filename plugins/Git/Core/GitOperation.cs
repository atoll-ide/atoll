using System;
using System.IO;

namespace GitPlugin.Core;

/// <summary>What git is in the middle of: an operation that stopped (usually on a conflict) and waits to be continued or undone.</summary>
public enum GitOperationKind
{
    None,
    Merge,
    Rebase,
    CherryPick,
    Revert,

    /// <summary><c>git am</c>: patches from mail being applied (the same folder as an old rebase, without "rebasing").</summary>
    ApplyMailbox,
}

/// <summary>
/// An operation in progress. <see cref="Target"/> is what the work comes from — the branch or commit rebased onto,
/// merged, cherry-picked or reverted — as a hash in what <see cref="GitOperationReader"/> reads; the client puts a
/// branch name there when one points at it. <see cref="Commit"/> is the commit being applied right now (rebase,
/// cherry-pick, revert), with its <see cref="Subject"/> when the client could read it. A rebase or git am knows its
/// <see cref="Step"/> of <see cref="Total"/>; several commits cherry-picked or reverted at once know only how many are
/// <see cref="Remaining"/>, the stopped one included (git does not keep the finished ones).
/// </summary>
public sealed record GitOperation(
    GitOperationKind Kind,
    string? Branch = null,
    string? Target = null,
    string? Commit = null,
    string? Subject = null,
    int Step = 0,
    int Total = 0,
    int Remaining = 0)
{
    public static readonly GitOperation None = new(GitOperationKind.None);

    public bool InProgress => Kind != GitOperationKind.None;

    /// <summary>"Skip this commit" makes sense: a rebase, several commits cherry-picked or reverted, git am.</summary>
    public bool CanSkip => Kind is GitOperationKind.Rebase or GitOperationKind.ApplyMailbox
        || (Kind is GitOperationKind.CherryPick or GitOperationKind.Revert && Remaining > 1);
}

/// <summary>
/// Reads the operation in progress from git's own files in the repository's git folder (<c>git rev-parse
/// --absolute-git-dir</c>; a worktree has its own). Nothing is run: these are the same files git's prompt
/// scripts (git-prompt.sh) look at.
/// </summary>
public static class GitOperationReader
{
    public static GitOperation Read(string gitDir)
    {
        // A rebase first: on a conflict it also leaves MERGE_MSG, and a rebase of merges may stop with MERGE_HEAD.
        var merge = Path.Combine(gitDir, "rebase-merge");
        if (Directory.Exists(merge))
        {
            return new GitOperation(GitOperationKind.Rebase,
                Branch: BranchName(ReadLine(merge, "head-name")),
                Target: ReadLine(merge, "onto"),
                Commit: ReadLine(gitDir, "REBASE_HEAD") ?? ReadLine(merge, "stopped-sha"),
                Step: ReadNumber(merge, "msgnum"),
                // Not told apart from "rebase -i": git 2.26+ writes rebase-merge/interactive for every rebase.
                Total: ReadNumber(merge, "end"));
        }

        var apply = Path.Combine(gitDir, "rebase-apply");
        if (Directory.Exists(apply))
        {
            var step = ReadNumber(apply, "next");
            var total = ReadNumber(apply, "last");
            return File.Exists(Path.Combine(apply, "applying"))
                ? new GitOperation(GitOperationKind.ApplyMailbox, Step: step, Total: total)
                : new GitOperation(GitOperationKind.Rebase,
                    Branch: BranchName(ReadLine(apply, "head-name")),
                    Target: ReadLine(apply, "onto"),
                    Commit: ReadLine(gitDir, "REBASE_HEAD"),
                    Step: step,
                    Total: total);
        }

        if (ReadLine(gitDir, "MERGE_HEAD") is { } mergeHead)
        {
            return new GitOperation(GitOperationKind.Merge, Target: mergeHead);
        }

        if (ReadLine(gitDir, "CHERRY_PICK_HEAD") is { } picked)
        {
            return new GitOperation(GitOperationKind.CherryPick, Target: picked, Commit: picked, Remaining: SequencerRemaining(gitDir));
        }

        if (ReadLine(gitDir, "REVERT_HEAD") is { } reverted)
        {
            return new GitOperation(GitOperationKind.Revert, Target: reverted, Commit: reverted, Remaining: SequencerRemaining(gitDir));
        }

        return GitOperation.None;
    }

    /// <summary>
    /// The message git prepared for the merge commit (MERGE_MSG: "Merge branch 'x'", and the conflicted files as
    /// "#" lines that git leaves out of the commit), without those lines; null when there is none.
    /// </summary>
    public static string? ReadMergeMessage(string gitDir)
    {
        try
        {
            var path = Path.Combine(gitDir, "MERGE_MSG");
            if (!File.Exists(path))
            {
                return null;
            }

            var lines = new System.Collections.Generic.List<string>();
            foreach (var line in File.ReadLines(path))
            {
                if (!line.StartsWith('#'))
                {
                    lines.Add(line.TrimEnd());
                }
            }

            var text = string.Join("\n", lines).Trim();
            return text.Length == 0 ? null : text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Several commits cherry-picked or reverted at once: git keeps the stopped one and the rest in sequencer/todo
    /// (the finished ones are not kept). One commit leaves no sequencer folder: 1.
    /// </summary>
    private static int SequencerRemaining(string gitDir) =>
        Math.Max(1, CountCommands(Path.Combine(gitDir, "sequencer", "todo")));

    private static int CountCommands(string path)
    {
        if (!File.Exists(path))
        {
            return 0;
        }

        var count = 0;
        foreach (var line in File.ReadLines(path))
        {
            var text = line.Trim();
            if (text.Length > 0 && text[0] != '#')
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>"refs/heads/feature" → "feature"; a rebase of a detached HEAD says "detached HEAD".</summary>
    private static string? BranchName(string? headName) =>
        headName is null || !headName.StartsWith("refs/", StringComparison.Ordinal) ? null
        : headName.StartsWith("refs/heads/", StringComparison.Ordinal) ? headName["refs/heads/".Length..]
        : headName;

    private static string? ReadLine(string folder, string name)
    {
        try
        {
            var path = Path.Combine(folder, name);
            if (!File.Exists(path))
            {
                return null;
            }

            using var reader = new StreamReader(path);
            var line = reader.ReadLine()?.Trim();
            return string.IsNullOrEmpty(line) ? null : line;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // git is writing it right now: the next refresh reads it
        }
    }

    private static int ReadNumber(string folder, string name) =>
        int.TryParse(ReadLine(folder, name), out var value) && value > 0 ? value : 0;
}
