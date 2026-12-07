using System;
using System.Collections.Generic;

namespace GitPlugin.Core;

/// <summary>
/// One changed file. <see cref="Index"/> is the staged state, <see cref="WorkTree"/> the unstaged one,
/// as in <c>git status</c>: 'M' modified, 'A' added, 'D' deleted, 'R' renamed, 'C' copied, 'U' conflict, '.' unchanged.
/// Untracked files have both set to '?'.
/// </summary>
public sealed record GitChange(string Path, string? OriginalPath, char Index, char WorkTree)
{
    public bool IsUntracked => Index == '?';
    public bool IsConflict => Index == 'U' || WorkTree == 'U' || (Index == 'A' && WorkTree == 'A') || (Index == 'D' && WorkTree == 'D');
    public bool HasStagedChange => !IsUntracked && !IsConflict && Index != '.';
    public bool HasUnstagedChange => IsUntracked || IsConflict || WorkTree != '.';
}

public sealed record GitStatus(
    string? Branch,
    bool IsDetached,
    bool IsInitial,
    string? Upstream,
    int Ahead,
    int Behind,
    IReadOnlyList<GitChange> Changes);

/// <summary>Parses <c>git status --porcelain=v2 --branch -z</c>.</summary>
public static class GitStatusParser
{
    public static GitStatus Parse(string output)
    {
        string? branch = null, upstream = null;
        bool detached = false, initial = false;
        int ahead = 0, behind = 0;
        var changes = new List<GitChange>();

        var entries = output.Split('\0');
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.Length == 0)
            {
                continue;
            }

            switch (entry[0])
            {
                case '#':
                    ParseHeader(entry, ref branch, ref detached, ref initial, ref upstream, ref ahead, ref behind);
                    break;

                case '1':
                {
                    // 1 XY sub mH mI mW hH hI path
                    var parts = entry.Split(' ', 9);
                    if (parts.Length == 9)
                    {
                        changes.Add(new GitChange(parts[8], null, parts[1][0], parts[1][1]));
                    }
                    break;
                }

                case '2':
                {
                    // 2 XY sub mH mI mW hH hI Xscore path, then the original path as the next entry
                    var parts = entry.Split(' ', 10);
                    if (parts.Length == 10)
                    {
                        var original = i + 1 < entries.Length ? entries[++i] : null;
                        changes.Add(new GitChange(parts[9], original, parts[1][0], parts[1][1]));
                    }
                    break;
                }

                case 'u':
                {
                    // u XY sub m1 m2 m3 mW h1 h2 h3 path
                    var parts = entry.Split(' ', 11);
                    if (parts.Length == 11)
                    {
                        changes.Add(new GitChange(parts[10], null, parts[1][0], parts[1][1]));
                    }
                    break;
                }

                case '?':
                    if (entry.Length > 2)
                    {
                        changes.Add(new GitChange(entry[2..], null, '?', '?'));
                    }
                    break;
            }
        }

        return new GitStatus(branch, detached, initial, upstream, ahead, behind, changes);
    }

    private static void ParseHeader(string entry, ref string? branch, ref bool detached, ref bool initial,
        ref string? upstream, ref int ahead, ref int behind)
    {
        // "# branch.oid <sha>|(initial)", "# branch.head <name>|(detached)", "# branch.upstream <name>", "# branch.ab +1 -2"
        var parts = entry.Split(' ');
        if (parts.Length < 3)
        {
            return;
        }

        switch (parts[1])
        {
            case "branch.oid":
                initial = parts[2] == "(initial)";
                break;
            case "branch.head":
                detached = parts[2] == "(detached)";
                branch = detached ? null : parts[2];
                break;
            case "branch.upstream":
                upstream = parts[2];
                break;
            case "branch.ab" when parts.Length >= 4:
                int.TryParse(parts[2].TrimStart('+'), out ahead);
                int.TryParse(parts[3].TrimStart('-'), out behind);
                break;
        }
    }
}
