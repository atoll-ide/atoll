using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;

namespace GitPlugin.Core;

public sealed record GitResult(int ExitCode, string Output, string Error)
{
    public bool Success => ExitCode == 0;

    /// <summary>Error text for the user: stderr, or stdout if stderr is empty.</summary>
    public string Message => (string.IsNullOrWhiteSpace(Error) ? Output : Error).Trim();
}

/// <summary>
/// Runs the installed git command line. Using the real git keeps behaviour identical to the terminal
/// and uses the user's own git configuration (name, e-mail, credentials, hooks).
/// </summary>
public sealed class GitClient
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Options for every git the IDE starts by itself. A repository's own .git/config (from a downloaded
    /// archive, a shared folder) must not run programs when the IDE merely looks at the folder:
    /// core.fsmonitor runs on every "status". See docs/SECURITY.md, S1. Hooks and filters of untrusted
    /// folders are the job of folder trust (S3).
    /// </summary>
    internal static readonly string[] SafeOptions = ["-c", "core.fsmonitor=false"];

    /// <summary>Commands that show diffs: an external diff tool or text conversion of the repository's config is not run.</summary>
    private static readonly HashSet<string> DiffCommands = new(StringComparer.Ordinal) { "diff", "show", "log" };

    /// <summary>The arguments of a git command with the safety options: before the command, and after it for diffs.</summary>
    internal static IEnumerable<string> WithSafeOptions(IReadOnlyList<string> args)
    {
        foreach (var option in SafeOptions)
        {
            yield return option;
        }

        for (var i = 0; i < args.Count; i++)
        {
            yield return args[i];
            if (i == 0 && DiffCommands.Contains(args[0]))
            {
                yield return "--no-ext-diff";
                yield return "--no-textconv";
            }
        }
    }

    /// <summary>Fetch, pull and push talk to a server and may be slow on big repositories.</summary>
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromMinutes(10);

    /// <summary>How many commits the history view loads.</summary>
    public const int DefaultLogLimit = 2000;
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public GitClient(string repositoryRoot)
    {
        RepositoryRoot = repositoryRoot;
    }

    public string RepositoryRoot { get; }

    /// <summary>Returns the repository root containing the folder, or null (not a repository, or git is not installed).</summary>
    public static async Task<string?> FindRepositoryRootAsync(string folder, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await RunAsync(folder, new[] { "rev-parse", "--show-toplevel" }, null, cancellationToken);
            if (!result.Success)
            {
                return null;
            }

            var root = result.Output.Trim();
            return root.Length == 0 ? null : Path.GetFullPath(root);
        }
        catch (Win32Exception)
        {
            return null; // git is not installed or not on PATH
        }
    }

    private string? _gitDir;

    /// <summary>The repository's git folder (a worktree's own one), asked once.</summary>
    public async Task<string?> GetGitDirAsync(CancellationToken cancellationToken = default)
    {
        if (_gitDir is null)
        {
            var result = await RunAsync(new[] { "rev-parse", "--absolute-git-dir" }, cancellationToken);
            if (result.Success && result.Output.Trim() is { Length: > 0 } dir)
            {
                _gitDir = Path.GetFullPath(dir);
            }
        }

        return _gitDir;
    }

    /// <summary>
    /// The merge, rebase, cherry-pick or revert in progress (<see cref="GitOperation.None"/> when there is none),
    /// with a branch name instead of the target's hash when a branch points at it, and the subject of the commit
    /// being applied.
    /// </summary>
    public async Task<GitOperation> GetOperationAsync(CancellationToken cancellationToken = default)
    {
        if (await GetGitDirAsync(cancellationToken) is not { } gitDir)
        {
            return GitOperation.None;
        }

        var operation = GitOperationReader.Read(gitDir);
        if (!operation.InProgress)
        {
            return operation;
        }

        if (operation.Target is { } target && operation.Kind is GitOperationKind.Rebase or GitOperationKind.Merge)
        {
            operation = operation with { Target = await NameOfAsync(target, cancellationToken) };
        }

        if (operation.Commit is { } commit)
        {
            var show = await RunAsync(new[] { "log", "-1", "--format=%h%x00%s", commit, "--" }, cancellationToken);
            if (show.Success && show.Output.TrimEnd('\n', '\r').Split('\0') is [var shortHash, var subject])
            {
                operation = operation with
                {
                    Commit = shortHash,
                    Subject = subject,
                    Target = operation.Kind is GitOperationKind.CherryPick or GitOperationKind.Revert ? shortHash : operation.Target,
                };
            }
        }

        return operation;
    }

    /// <summary>The message git prepared for the merge in progress, or null.</summary>
    public async Task<string?> GetMergeMessageAsync(CancellationToken cancellationToken = default) =>
        await GetGitDirAsync(cancellationToken) is { } gitDir ? GitOperationReader.ReadMergeMessage(gitDir) : null;

    /// <summary>A branch that points at the commit (local first, then remote), or its short hash.</summary>
    private async Task<string> NameOfAsync(string hash, CancellationToken cancellationToken)
    {
        var refs = await RunAsync(new[] { "for-each-ref", "--points-at", hash, "--format=%(refname)", "refs/heads", "refs/remotes" }, cancellationToken);
        if (refs.Success)
        {
            var names = refs.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (names.FirstOrDefault(n => n.StartsWith("refs/heads/", StringComparison.Ordinal)) is { } local)
            {
                return local["refs/heads/".Length..];
            }

            if (names.FirstOrDefault(n => n.StartsWith("refs/remotes/", StringComparison.Ordinal) && !n.EndsWith("/HEAD", StringComparison.Ordinal)) is { } remote)
            {
                return remote["refs/remotes/".Length..];
            }
        }

        var shortHash = await RunAsync(new[] { "rev-parse", "--short", hash }, cancellationToken);
        return shortHash.Success && shortHash.Output.Trim() is { Length: > 0 } text ? text : hash;
    }

    public async Task<GitStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(new[] { "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all" }, cancellationToken);
        if (!result.Success)
        {
            throw new InvalidOperationException(result.Message);
        }

        return GitStatusParser.Parse(result.Output);
    }

    public Task<GitResult> StageAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default) =>
        RunAsync(new[] { "add", "--" }.Concat(paths).ToArray(), cancellationToken);

    public Task<GitResult> StageAllAsync(CancellationToken cancellationToken = default) =>
        RunAsync(new[] { "add", "-A" }, cancellationToken);

    /// <summary>Removes files from the index, keeping the working tree. Works before the first commit too.</summary>
    public Task<GitResult> UnstageAsync(IEnumerable<string> paths, bool isInitial, CancellationToken cancellationToken = default)
    {
        var args = isInitial
            ? new[] { "rm", "--cached", "-r", "-q", "--" }
            : new[] { "restore", "--staged", "--" };
        return RunAsync(args.Concat(paths).ToArray(), cancellationToken);
    }

    /// <summary>Commits the index. The message is passed through stdin, so any text (quotes, new lines) is safe.</summary>
    public Task<GitResult> CommitAsync(string message, CancellationToken cancellationToken = default) =>
        RunAsync(RepositoryRoot, new[] { "commit", "-F", "-" }, message, cancellationToken);

    /// <summary>Unified diff of one file: staged (index vs HEAD), unstaged (working tree vs index) or a new untracked file.</summary>
    public async Task<string> GetDiffAsync(GitChange change, bool staged, CancellationToken cancellationToken = default)
    {
        GitResult result;
        if (change.IsUntracked)
        {
            // --no-index exits with 1 when the files differ, which is the normal case here.
            result = await RunAsync(new[] { "diff", "--no-index", "--", "/dev/null", change.Path }, cancellationToken);
            if (result.ExitCode is 0 or 1)
            {
                return result.Output;
            }
        }
        else
        {
            var args = staged
                ? new[] { "diff", "--cached", "--", change.Path }
                : new[] { "diff", "--", change.Path };
            result = await RunAsync(args, cancellationToken);
            if (result.Success)
            {
                return result.Output;
            }
        }

        throw new InvalidOperationException(result.Message);
    }

    // ---------- Branches ----------

    public async Task<List<GitBranch>> GetBranchesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(new[]
        {
            "for-each-ref", $"--format={GitHistoryParser.BranchFormat}", "--sort=-committerdate", "refs/heads", "refs/remotes"
        }, cancellationToken);
        if (!result.Success)
        {
            throw new InvalidOperationException(result.Message);
        }

        return GitHistoryParser.ParseBranches(result.Output);
    }

    /// <summary>Switches to a local branch. Git refuses if uncommitted changes would be overwritten.</summary>
    public Task<GitResult> SwitchAsync(string branch, CancellationToken cancellationToken = default) =>
        RunAsync(new[] { "switch", branch }, cancellationToken);

    /// <summary>Creates a local branch that tracks a remote one (e.g. "origin/feature") and switches to it.</summary>
    public Task<GitResult> SwitchToRemoteAsync(string remoteBranch, CancellationToken cancellationToken = default) =>
        RunAsync(new[] { "switch", "--track", remoteBranch }, cancellationToken);

    /// <summary>Creates a new branch from the current commit and switches to it.</summary>
    public Task<GitResult> CreateBranchAsync(string name, CancellationToken cancellationToken = default) =>
        RunAsync(new[] { "switch", "-c", name }, cancellationToken);

    public Task<GitResult> RenameBranchAsync(string oldName, string newName, CancellationToken cancellationToken = default) =>
        RunAsync(new[] { "branch", "-m", oldName, newName }, cancellationToken);

    /// <summary>Deletes a local branch. Without force git refuses to delete unmerged work.</summary>
    public Task<GitResult> DeleteBranchAsync(string name, bool force, CancellationToken cancellationToken = default) =>
        RunAsync(new[] { "branch", force ? "-D" : "-d", name }, cancellationToken);

    // ---------- Stash ----------

    /// <summary>Saved changes, the newest first (stash@{0}).</summary>
    public async Task<List<GitStash>> GetStashesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(new[] { "stash", "list", "--format=%gd%x1f%gs%x1f%ct" }, cancellationToken);
        return result.Success ? GitHistoryParser.ParseStashes(result.Output) : new List<GitStash>();
    }

    /// <summary>Puts the uncommitted changes (new files too) aside and leaves a clean working folder.</summary>
    public Task<GitResult> StashAsync(string? message, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "stash", "push", "--include-untracked" };
        if (!string.IsNullOrWhiteSpace(message))
        {
            args.Add("-m");
            args.Add(message.Trim());
        }

        return RunAsync(args.ToArray(), cancellationToken);
    }

    /// <summary>Brings saved changes back; <paramref name="drop"/> removes them from the list if that went well (pop).</summary>
    public Task<GitResult> ApplyStashAsync(string stash, bool drop, CancellationToken cancellationToken = default) =>
        RunAsync(new[] { "stash", drop ? "pop" : "apply", stash }, cancellationToken);

    public Task<GitResult> DropStashAsync(string stash, CancellationToken cancellationToken = default) =>
        RunAsync(new[] { "stash", "drop", stash }, cancellationToken);

    /// <summary>What a stash holds, as a diff (tracked files; new files are listed by git show -u from git 2.32).</summary>
    public async Task<string> GetStashDiffAsync(string stash, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(new[] { "stash", "show", "-p", "--include-untracked", stash }, cancellationToken);
        if (!result.Success)
        {
            result = await RunAsync(new[] { "stash", "show", "-p", stash }, cancellationToken); // an older git
        }

        return result.Success ? result.Output : throw new InvalidOperationException(result.Message);
    }

    // ---------- Comparing branches ----------

    /// <summary>
    /// The current branch against another: commits only in each of them (by the merge base), the commits the other
    /// one would bring, and the files that differ between their tips.
    /// </summary>
    public async Task<GitBranchComparison> CompareWithAsync(string other, CancellationToken cancellationToken = default)
    {
        var counts = await RunAsync(new[] { "rev-list", "--left-right", "--count", $"HEAD...{other}" }, cancellationToken);
        if (!counts.Success)
        {
            throw new InvalidOperationException(counts.Message);
        }

        var parts = counts.Output.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var ahead = parts.Length > 0 && int.TryParse(parts[0], out var a) ? a : 0;
        var behind = parts.Length > 1 && int.TryParse(parts[1], out var b) ? b : 0;

        var log = await RunAsync(new[] { "log", "--decorate=full", $"--format={GitHistoryParser.LogFormat}", "-n200", $"HEAD..{other}" }, cancellationToken);
        var files = await RunAsync(new[] { "diff", "--name-status", "-z", "-M", "HEAD", other }, cancellationToken);
        if (!files.Success)
        {
            throw new InvalidOperationException(files.Message);
        }

        return new GitBranchComparison(other, ahead, behind,
            log.Success ? GitHistoryParser.ParseLog(log.Output) : new List<GitCommit>(),
            GitHistoryParser.ParseNameStatus(files.Output));
    }

    /// <summary>The diff of one file between the current branch and another (as the other one has it).</summary>
    public async Task<string> GetBranchFileDiffAsync(string other, GitCommitFile file, CancellationToken cancellationToken = default)
    {
        var paths = file.OldPath is null ? new[] { file.Path } : new[] { file.OldPath, file.Path };
        var result = await RunAsync(new[] { "diff", "-M", "HEAD", other, "--" }.Concat(paths).ToArray(), cancellationToken);
        return result.Success ? result.Output : throw new InvalidOperationException(result.Message);
    }

    /// <summary>Applies one commit on top of the current branch. A conflict stops it: resolve, stage, commit.</summary>
    public Task<GitResult> CherryPickAsync(string hash, CancellationToken cancellationToken = default) =>
        RunAsync(new[] { "cherry-pick", hash }, cancellationToken);

    /// <summary>Gives up a cherry-pick stopped on conflicts: the branch and files go back to how they were.</summary>
    public Task<GitResult> AbortCherryPickAsync(CancellationToken cancellationToken = default) =>
        AbortAsync(GitOperationKind.CherryPick, cancellationToken);

    // ---------- Merge and rebase, and operations stopped on conflicts ----------

    /// <summary>A merge or rebase of many commits (hooks run on each) may take longer than a quick command.</summary>
    private static readonly TimeSpan LongTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Merges a branch into the current one with git's own message ("Merge branch 'x'"). A conflict stops it
    /// (<see cref="GetOperationAsync"/> says so): resolve, then <see cref="ContinueAsync"/> or <see cref="AbortAsync"/>.
    /// With <paramref name="autoStash"/> uncommitted changes are put aside first and brought back after (git 2.27+).
    /// </summary>
    public Task<GitResult> MergeAsync(string branch, bool autoStash = false, CancellationToken cancellationToken = default) =>
        RunAsync(RepositoryRoot, autoStash ? new[] { "merge", "--no-edit", "--autostash", branch } : new[] { "merge", "--no-edit", branch },
            null, cancellationToken, LongTimeout);

    /// <summary>
    /// Replays the current branch's own commits on top of <paramref name="onto"/>. A conflict stops it on that commit:
    /// resolve, then continue, skip the commit or abort. <paramref name="autoStash"/> as in <see cref="MergeAsync"/>.
    /// </summary>
    public Task<GitResult> RebaseAsync(string onto, bool autoStash = false, CancellationToken cancellationToken = default) =>
        RunAsync(RepositoryRoot, autoStash ? new[] { "rebase", "--autostash", onto } : new[] { "rebase", onto },
            null, cancellationToken, LongTimeout);

    /// <summary>
    /// Goes on with the stopped operation once its conflicts are resolved and staged: commits with the message git
    /// prepared (a merge's "Merge branch…", the original commit's) and, for a rebase or several commits, goes on
    /// to the next one — which may stop on a conflict again. A merge commit can get the user's own
    /// <paramref name="message"/> instead.
    /// </summary>
    public Task<GitResult> ContinueAsync(GitOperationKind kind, string? message = null, CancellationToken cancellationToken = default) =>
        kind == GitOperationKind.Merge && !string.IsNullOrWhiteSpace(message)
            ? RunAsync(RepositoryRoot, new[] { "commit", "-F", "-" }, message, cancellationToken, LongTimeout)
            : RunAsync(RepositoryRoot, new[] { CommandOf(kind), "--continue" }, null, cancellationToken, LongTimeout);

    /// <summary>Drops the commit the operation stopped on and goes on with the rest (not for a merge).</summary>
    public Task<GitResult> SkipAsync(GitOperationKind kind, CancellationToken cancellationToken = default) =>
        kind == GitOperationKind.Merge
            ? Task.FromResult(new GitResult(1, "", "A merge has no commit to skip"))
            : RunAsync(RepositoryRoot, new[] { CommandOf(kind), "--skip" }, null, cancellationToken, LongTimeout);

    /// <summary>Gives the operation up: the branch and the files go back to how they were before it started.</summary>
    public Task<GitResult> AbortAsync(GitOperationKind kind, CancellationToken cancellationToken = default) =>
        RunAsync(RepositoryRoot, new[] { CommandOf(kind), "--abort" }, null, cancellationToken, LongTimeout);

    private static string CommandOf(GitOperationKind kind) => kind switch
    {
        GitOperationKind.Merge => "merge",
        GitOperationKind.Rebase => "rebase",
        GitOperationKind.CherryPick => "cherry-pick",
        GitOperationKind.Revert => "revert",
        GitOperationKind.ApplyMailbox => "am",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "No operation in progress"),
    };

    // ---------- Sync with the server ----------

    public Task<GitResult> FetchAsync(CancellationToken cancellationToken = default) =>
        RunAsync(RepositoryRoot, new[] { "fetch", "--all", "--prune" }, null, cancellationToken, NetworkTimeout);

    /// <summary>Pull with the user's own settings (merge or rebase, as configured in git).</summary>
    public Task<GitResult> PullAsync(CancellationToken cancellationToken = default) =>
        RunAsync(RepositoryRoot, new[] { "pull", "--no-edit" }, null, cancellationToken, NetworkTimeout);

    /// <summary>
    /// Pushes the current branch. A branch without an upstream is pushed with -u to the first remote
    /// ("origin" if it exists), so later push/pull work without arguments.
    /// </summary>
    public async Task<GitResult> PushAsync(string? currentBranch, bool hasUpstream, CancellationToken cancellationToken = default)
    {
        if (hasUpstream || currentBranch is null)
        {
            return await RunAsync(RepositoryRoot, new[] { "push" }, null, cancellationToken, NetworkTimeout);
        }

        var remotes = await RunAsync(new[] { "remote" }, cancellationToken);
        var names = remotes.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0)
        {
            return new GitResult(1, "", L.T("git.noRemote", "The repository has no remote (git remote is empty)"));
        }

        var remote = names.Contains("origin") ? "origin" : names[0];
        return await RunAsync(RepositoryRoot, new[] { "push", "-u", remote, currentBranch }, null, cancellationToken, NetworkTimeout);
    }

    // ---------- History ----------

    /// <param name="allBranches">All local and remote branches and tags, or only the current branch.</param>
    public async Task<List<GitCommit>> GetLogAsync(bool allBranches, int limit = DefaultLogLimit, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "log", "--topo-order", "--decorate=full", $"--format={GitHistoryParser.LogFormat}", $"-n{limit}" };
        if (allBranches)
        {
            args.Add("--all");
        }

        var result = await RunAsync(args.ToArray(), cancellationToken);
        if (!result.Success)
        {
            // A repository without commits has no history yet: not an error for the user.
            if (result.Message.Contains("does not have any commits"))
            {
                return new List<GitCommit>();
            }
            throw new InvalidOperationException(result.Message);
        }

        return GitHistoryParser.ParseLog(result.Output);
    }

    /// <summary>Full message, author e-mail and changed files (compared with the first parent).</summary>
    public async Task<GitCommitDetails> GetCommitDetailsAsync(string hash, CancellationToken cancellationToken = default)
    {
        var show = await RunAsync(new[] { "show", "-s", "--format=%H%x1f%an%x1f%ae%x1f%at%x1f%P%x1f%B", hash }, cancellationToken);
        if (!show.Success)
        {
            throw new InvalidOperationException(show.Message);
        }

        var f = show.Output.Split(GitHistoryParser.Field, 6);
        if (f.Length < 6)
        {
            throw new InvalidOperationException(L.T("git.commitParse", "Could not parse the commit"));
        }

        var parents = f[4].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var time = long.TryParse(f[3], out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix) : DateTimeOffset.MinValue;

        var diffArgs = parents.Length == 0
            ? new[] { "diff-tree", "-r", "--root", "--no-commit-id", "--name-status", "-z", "-M", hash }
            : new[] { "diff-tree", "-r", "--name-status", "-z", "-M", parents[0], hash };
        var files = await RunAsync(diffArgs, cancellationToken);
        if (!files.Success)
        {
            throw new InvalidOperationException(files.Message);
        }

        return new GitCommitDetails(f[0], f[1], f[2], time, parents, f[5].Trim(), GitHistoryParser.ParseNameStatus(files.Output));
    }

    /// <summary>Diff of one file in a commit, compared with its first parent.</summary>
    public async Task<string> GetCommitFileDiffAsync(GitCommitDetails commit, GitCommitFile file, CancellationToken cancellationToken = default)
    {
        var paths = file.OldPath is null ? new[] { file.Path } : new[] { file.OldPath, file.Path };
        var args = commit.Parents.Count == 0
            ? new[] { "show", "--format=", "-M", commit.Hash, "--" }.Concat(paths).ToArray()
            : new[] { "diff", "-M", commit.Parents[0], commit.Hash, "--" }.Concat(paths).ToArray();

        var result = await RunAsync(args, cancellationToken);
        if (!result.Success)
        {
            throw new InvalidOperationException(result.Message);
        }

        return result.Output;
    }

    /// <summary>Path of a file inside the repository, with forward slashes; null if it is outside.</summary>
    public string? RelativePath(string fullPath)
    {
        var relative = Path.GetRelativePath(RepositoryRoot, fullPath);
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? null
            : relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>The file as it is in the last commit, or null (not in git, new, a binary that cannot be shown).</summary>
    public async Task<string?> GetCommittedTextAsync(string fullPath, CancellationToken cancellationToken = default)
    {
        if (RelativePath(fullPath) is not { } relative)
        {
            return null;
        }

        // As bytes: the file may be UTF-16 or have a BOM; decoded the way the editor opens files.
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = RepositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in WithSafeOptions(["-c", "core.quotepath=false", "--no-pager", "show", $"HEAD:{relative}"]))
        {
            info.ArgumentList.Add(arg);
        }

        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var process = new Process { StartInfo = info };
        process.Start();
        using var bytes = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(bytes, cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await copy;
        await errors;
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
        {
            return null;
        }

        var content = bytes.ToArray();
        return Array.IndexOf(content, (byte)0, 0, Math.Min(content.Length, 8000)) >= 0 && !LooksUtf16(content)
            ? null // binary
            : Atoll.Core.Files.TextFile.Decode(content).Text;
    }

    private static bool LooksUtf16(byte[] bytes) =>
        bytes.Length >= 2 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF);

    /// <summary>
    /// Who last changed each line of <paramref name="contents"/> (the text in the editor, saved or not):
    /// <c>git blame --porcelain --contents -</c>. Lines not committed yet come with an all-zero hash.
    /// </summary>
    public async Task<List<BlameLine>> GetBlameAsync(string fullPath, string contents, CancellationToken cancellationToken = default)
    {
        if (RelativePath(fullPath) is not { } relative)
        {
            throw new InvalidOperationException(L.T("git.outsideRepo", "the file is outside the repository"));
        }

        var result = await RunAsync(RepositoryRoot, new[] { "blame", "--porcelain", "--contents", "-", "--", relative }, contents, cancellationToken);
        if (!result.Success)
        {
            throw new InvalidOperationException(result.Message);
        }

        return BlameParser.Parse(result.Output);
    }

    /// <summary>Ignored files and folders that are not in git ("bin/" for a whole ignored folder).</summary>
    public async Task<List<string>> GetIgnoredAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(new[] { "ls-files", "--others", "--ignored", "--exclude-standard", "--directory", "-z" }, cancellationToken);
        return result.Success ? GitTreeMarks.ParseIgnored(result.Output) : new List<string>();
    }

    /// <summary>Full path of a path reported by git (relative to the repository root, with forward slashes).</summary>
    public string FullPath(string gitPath) =>
        Path.GetFullPath(Path.Combine(RepositoryRoot, gitPath.Replace('/', Path.DirectorySeparatorChar)));

    public Task<GitResult> RunAsync(string[] args, CancellationToken cancellationToken = default) =>
        RunAsync(RepositoryRoot, args, null, cancellationToken);

    private static async Task<GitResult> RunAsync(string workingDirectory, string[] args, string? input,
        CancellationToken cancellationToken, TimeSpan? timeoutOverride = null)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (input is not null)
        {
            info.StandardInputEncoding = Utf8;
        }

        // Plain, machine-readable output: no colors, no pager, no escaping of non-ASCII file names,
        // and never wait for a password prompt in the background.
        foreach (var option in new[] { "-c", "core.quotepath=false", "-c", "color.ui=false", "--no-pager" })
        {
            info.ArgumentList.Add(option);
        }
        foreach (var arg in WithSafeOptions(args))
        {
            info.ArgumentList.Add(arg);
        }
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["LC_ALL"] = "C.UTF-8";
        // Nobody would see an editor started in the background, and git would wait for it forever: "continue" and
        // merges keep the message git prepared ("true" is run by git's shell, also on Windows). A commit with no
        // message of its own then stops with "empty message" instead of hanging.
        info.Environment["GIT_EDITOR"] = "true";
        info.Environment["GIT_SEQUENCE_EDITOR"] = "true";

        using var process = new Process { StartInfo = info };
        process.Start();

        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);

        if (input is not null)
        {
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(timeoutOverride ?? Timeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }

        return new GitResult(process.ExitCode, await stdout, await stderr);
    }
}
