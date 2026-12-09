using System;
using System.Collections.Generic;
using System.Linq;

namespace GitPlugin.Core;

public enum GitRefKind
{
    LocalBranch,
    RemoteBranch,
    Tag,

    /// <summary>Detached HEAD (no branch checked out).</summary>
    Head
}

/// <param name="IsHead">True for the branch HEAD points to ("HEAD -> main").</param>
public sealed record GitRef(string Name, GitRefKind Kind, bool IsHead);

public sealed record GitCommit(
    string Hash,
    IReadOnlyList<string> Parents,
    string Author,
    DateTimeOffset Time,
    IReadOnlyList<GitRef> Refs,
    string Subject)
{
    public string ShortHash => Hash.Length > 7 ? Hash[..7] : Hash;
    public bool IsHead => Refs.Any(r => r.IsHead || r.Kind == GitRefKind.Head);
}

/// <summary>A branch from <c>git for-each-ref</c>. Ahead/behind are relative to its upstream.</summary>
public sealed record GitBranch(
    string Name,
    bool IsRemote,
    bool IsCurrent,
    string? Upstream,
    int Ahead,
    int Behind,
    bool UpstreamGone,
    string ShortHash,
    DateTimeOffset CommitTime);

/// <summary>A file changed by a commit. Status: A, M, D, R (renamed), C (copied), T (type changed).</summary>
public sealed record GitCommitFile(char Status, string Path, string? OldPath);

/// <summary>Saved changes: "stash@{0}", the message git keeps ("On main: my work" / "WIP on main: …") and when.</summary>
public sealed record GitStash(string Ref, string Message, DateTimeOffset Time);

/// <summary>
/// The current branch against <see cref="Other"/>: commits only in the current one (<see cref="Ahead"/>) and only
/// in the other (<see cref="Behind"/>, listed in <see cref="Incoming"/>), and the files that differ.
/// </summary>
public sealed record GitBranchComparison(string Other, int Ahead, int Behind, IReadOnlyList<GitCommit> Incoming, IReadOnlyList<GitCommitFile> Files);

public sealed record GitCommitDetails(
    string Hash,
    string Author,
    string Email,
    DateTimeOffset Time,
    IReadOnlyList<string> Parents,
    string Message,
    IReadOnlyList<GitCommitFile> Files);

/// <summary>Parsers for the formats requested by <see cref="GitClient"/>. Fields are separated by \x1f, records by \x1e.</summary>
public static class GitHistoryParser
{
    public const char Field = '\x1f';
    public const char Record = '\x1e';

    /// <summary>Format for <c>git log --decorate=full</c>: hash, parents, author, time, refs, subject.</summary>
    public const string LogFormat = "%H%x1f%P%x1f%an%x1f%at%x1f%D%x1f%s%x1e";

    /// <summary>Format for <c>git for-each-ref refs/heads refs/remotes</c>.</summary>
    public const string BranchFormat =
        "%(refname)%1f%(refname:short)%1f%(objectname:short)%1f%(upstream:short)%1f%(upstream:track,nobracket)%1f%(HEAD)%1f%(committerdate:unix)";

    public static List<GitCommit> ParseLog(string output)
    {
        var commits = new List<GitCommit>();
        foreach (var raw in output.Split(Record))
        {
            var record = raw.TrimStart('\r', '\n');
            if (record.Length == 0)
            {
                continue;
            }

            var f = record.Split(Field);
            if (f.Length < 6)
            {
                continue;
            }

            var parents = f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var time = long.TryParse(f[3], out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix) : DateTimeOffset.MinValue;
            commits.Add(new GitCommit(f[0], parents, f[2], time, ParseRefs(f[4]), f[5]));
        }

        return commits;
    }

    /// <summary>Parses %D with --decorate=full: "HEAD -> refs/heads/main, tag: refs/tags/v1, refs/remotes/origin/main".</summary>
    public static List<GitRef> ParseRefs(string decoration)
    {
        var refs = new List<GitRef>();
        foreach (var part in decoration.Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            var item = part.Trim();
            var isHead = false;

            if (item == "HEAD")
            {
                refs.Add(new GitRef("HEAD", GitRefKind.Head, true));
                continue;
            }

            if (item.StartsWith("HEAD -> "))
            {
                isHead = true;
                item = item["HEAD -> ".Length..];
            }

            if (item.StartsWith("tag: "))
            {
                item = item["tag: ".Length..];
            }

            if (item.StartsWith("refs/heads/"))
            {
                refs.Add(new GitRef(item["refs/heads/".Length..], GitRefKind.LocalBranch, isHead));
            }
            else if (item.StartsWith("refs/remotes/"))
            {
                var name = item["refs/remotes/".Length..];
                if (!name.EndsWith("/HEAD"))
                {
                    refs.Add(new GitRef(name, GitRefKind.RemoteBranch, false));
                }
            }
            else if (item.StartsWith("refs/tags/"))
            {
                refs.Add(new GitRef(item["refs/tags/".Length..], GitRefKind.Tag, false));
            }
        }

        // Current branch first, then local branches, remote branches, tags.
        return refs.OrderByDescending(r => r.IsHead).ThenBy(r => r.Kind).ToList();
    }

    public static List<GitBranch> ParseBranches(string output)
    {
        var branches = new List<GitBranch>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.TrimEnd('\r').Split(Field);
            if (f.Length < 7)
            {
                continue;
            }

            var fullRef = f[0];
            var isRemote = fullRef.StartsWith("refs/remotes/");
            if (isRemote && fullRef.EndsWith("/HEAD"))
            {
                continue; // origin/HEAD is just a pointer to the default branch
            }

            var (ahead, behind, gone) = ParseTrack(f[4]);
            var time = long.TryParse(f[6], out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix) : DateTimeOffset.MinValue;
            branches.Add(new GitBranch(
                f[1], isRemote, f[5].Trim() == "*",
                string.IsNullOrEmpty(f[3]) ? null : f[3],
                ahead, behind, gone, f[2], time));
        }

        return branches;
    }

    /// <summary>"ahead 3", "behind 2", "ahead 1, behind 2", "gone" or empty.</summary>
    public static (int Ahead, int Behind, bool Gone) ParseTrack(string track)
    {
        int ahead = 0, behind = 0;
        if (track.Trim() == "gone")
        {
            return (0, 0, true);
        }

        foreach (var part in track.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var words = part.Split(' ');
            if (words.Length == 2 && int.TryParse(words[1], out var n))
            {
                if (words[0] == "ahead") ahead = n;
                else if (words[0] == "behind") behind = n;
            }
        }

        return (ahead, behind, false);
    }

    /// <summary>"git stash list --format=%gd%x1f%gs%x1f%ct": one stash per line.</summary>
    public static List<GitStash> ParseStashes(string output)
    {
        var result = new List<GitStash>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.TrimEnd('\r').Split(Field);
            if (f.Length < 3 || !f[0].StartsWith("stash@{", StringComparison.Ordinal))
            {
                continue;
            }

            var time = long.TryParse(f[2], out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix) : DateTimeOffset.MinValue;
            result.Add(new GitStash(f[0], f[1], time));
        }

        return result;
    }

    /// <summary>Parses <c>git diff-tree -r --name-status -z -M</c>: "M\0path\0R100\0old\0new\0".</summary>
    public static List<GitCommitFile> ParseNameStatus(string output)
    {
        var files = new List<GitCommitFile>();
        var parts = output.Split('\0');
        for (var i = 0; i < parts.Length; i++)
        {
            var status = parts[i];
            if (status.Length == 0)
            {
                continue;
            }

            var kind = status[0];
            if (kind is 'R' or 'C')
            {
                if (i + 2 >= parts.Length) break;
                files.Add(new GitCommitFile(kind, parts[i + 2], parts[i + 1]));
                i += 2;
            }
            else
            {
                if (i + 1 >= parts.Length) break;
                files.Add(new GitCommitFile(kind, parts[i + 1], null));
                i += 1;
            }
        }

        return files;
    }
}
