using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Atoll.Core.Terminal;

public enum CompletionKind
{
    Folder,
    File,
    Branch,
    RemoteBranch,
    Remote,
    Tag,
}

/// <summary>A suggestion. <see cref="InsertText"/> replaces the whole word being typed.</summary>
public sealed record CompletionItem(string Label, string InsertText, CompletionKind Kind, string? Detail = null)
{
    public bool IsFolder => Kind == CompletionKind.Folder;
}

/// <summary>Suggestions for the word being typed; <see cref="ReplaceLength"/> is its length as typed (with quotes).</summary>
public sealed record CompletionResult(int ReplaceLength, string Word, IReadOnlyList<CompletionItem> Items)
{
    public static CompletionResult Empty { get; } = new(0, "", Array.Empty<CompletionItem>());
}

/// <summary>Names of a repository that the terminal can suggest.</summary>
[PluginApi]
public sealed record GitNames(
    IReadOnlyList<string> Branches,
    IReadOnlyList<string> RemoteBranches,
    IReadOnlyList<string> Remotes,
    IReadOnlyList<string> Tags)
{
    public static GitNames None { get; } = new(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
}

/// <summary>
/// Name completion for the terminal: files and folders (folders only after cd), and in git commands
/// branches, remotes and tags of the repository. Works on the line typed after the prompt.
/// </summary>
public static class TerminalCompletion
{
    public const int MaxItems = 60;
    private const int MaxDirectoryEntries = 5000;

    private static readonly HashSet<string> ChangeDirectory = new(StringComparer.OrdinalIgnoreCase)
    {
        "cd", "chdir", "pushd", "set-location", "sl", "push-location",
    };

    // git subcommands whose arguments are revisions (branches, tags), and which of them also take paths.
    private static readonly HashSet<string> GitRevisionCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "checkout", "switch", "merge", "rebase", "cherry-pick", "log", "show", "diff", "reset", "revert",
        "branch", "tag", "range-diff", "whatchanged", "difftool", "worktree",
    };

    private static readonly HashSet<string> GitRevisionAndPathCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "checkout", "log", "diff", "reset", "difftool", "whatchanged",
    };

    private static readonly HashSet<string> GitPathCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "add", "rm", "mv", "restore", "blame", "stage", "clean", "annotate",
    };

    private static readonly HashSet<string> GitRemoteCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "fetch", "pull", "push",
    };

    /// <summary>
    /// Computes suggestions. <paramref name="force"/> (Ctrl+Space) also lists everything for an empty word.
    /// <paramref name="git"/> is only called inside git commands.
    /// </summary>
    public static async Task<CompletionResult> CompleteAsync(
        string line, string cwd, ShellKind shell, bool force,
        Func<CancellationToken, Task<GitNames>> git, CancellationToken cancellationToken = default)
    {
        var tokens = CommandLine.Tokenize(line, shell);
        var word = tokens[^1];
        var args = tokens.Take(tokens.Count - 1).ToList();

        if (word.Text.Length == 0 && !force)
        {
            return CompletionResult.Empty;
        }

        if (word.IsOption && word.Text.Length > 0)
        {
            return CompletionResult.Empty;
        }

        var items = new List<CompletionItem>();
        if (args.Count == 0)
        {
            // Command position: commands are a later feature; paths only when it already looks like one.
            if (LooksLikePath(word.Text))
            {
                items.AddRange(CompletePath(word.Text, cwd, shell, foldersOnly: false));
            }
        }
        else
        {
            var command = Path.GetFileNameWithoutExtension(args[0].Text);
            if (ChangeDirectory.Contains(command))
            {
                items.AddRange(CompletePath(word.Text, cwd, shell, foldersOnly: true));
            }
            else if (command.Equals("git", StringComparison.OrdinalIgnoreCase))
            {
                items.AddRange(await CompleteGitAsync(args, word.Text, cwd, shell, git, cancellationToken));
            }
            else
            {
                items.AddRange(CompletePath(word.Text, cwd, shell, foldersOnly: false));
            }
        }

        return new CompletionResult(word.Raw.Length, word.Text, items.Take(MaxItems).ToList());
    }

    private static async Task<IEnumerable<CompletionItem>> CompleteGitAsync(
        List<CommandToken> args, string word, string cwd, ShellKind shell,
        Func<CancellationToken, Task<GitNames>> git, CancellationToken cancellationToken)
    {
        // args[0] is git; the subcommand is the first word that is not an option.
        var rest = args.Skip(1).Where(a => !a.IsOption).Select(a => a.Text).ToList();
        if (rest.Count == 0)
        {
            return Array.Empty<CompletionItem>(); // subcommand names: part of command completion later
        }

        var sub = rest[0];
        var position = rest.Count - 1; // index of the word being typed among the arguments
        var paths = GitPathCommands.Contains(sub) || GitRevisionAndPathCommands.Contains(sub);

        var result = new List<CompletionItem>();
        if (GitRemoteCommands.Contains(sub) || GitRevisionCommands.Contains(sub))
        {
            var names = await git(cancellationToken);
            if (GitRemoteCommands.Contains(sub))
            {
                if (position == 0)
                {
                    result.AddRange(Rank(names.Remotes, word, CompletionKind.Remote, "remote"));
                }
                else if (sub.Equals("push", StringComparison.OrdinalIgnoreCase))
                {
                    result.AddRange(Rank(names.Branches, word, CompletionKind.Branch, null));
                }
                else
                {
                    // fetch/pull origin <branch>: the branch names on that remote, without the prefix.
                    var prefix = rest[1] + "/";
                    var onRemote = names.RemoteBranches
                        .Where(b => b.StartsWith(prefix, StringComparison.Ordinal))
                        .Select(b => b[prefix.Length..]);
                    result.AddRange(Rank(onRemote, word, CompletionKind.RemoteBranch, rest[1]));
                }
            }
            else
            {
                result.AddRange(Rank(names.Branches, word, CompletionKind.Branch, null));
                result.AddRange(Rank(names.RemoteBranches, word, CompletionKind.RemoteBranch, "remote"));
                result.AddRange(Rank(names.Tags, word, CompletionKind.Tag, "tag"));
            }
        }

        if (paths)
        {
            result.AddRange(CompletePath(word, cwd, shell, foldersOnly: false));
        }

        return result;
    }

    /// <summary>Names that start with the word first, then names that contain it; case-insensitive.</summary>
    private static IEnumerable<CompletionItem> Rank(IEnumerable<string> names, string word, CompletionKind kind, string? detail)
    {
        return names
            .Select(n => (Name: n, Score: MatchScore(n, word)))
            .Where(x => x.Score >= 0)
            .OrderBy(x => x.Score)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new CompletionItem(x.Name, x.Name, kind, detail));
    }

    /// <summary>0: starts with the word, 1: a part after / - _ . starts with it, 2: contains it, -1: no match.</summary>
    internal static int MatchScore(string name, string word)
    {
        if (word.Length == 0 || name.StartsWith(word, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var index = name.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return -1;
        }

        return "/-_. ".Contains(name[index - 1]) ? 1 : 2;
    }

    private static bool LooksLikePath(string word) =>
        word.StartsWith('.') || word.StartsWith('~') || word.Contains('/') || word.Contains('\\') ||
        (word.Length >= 2 && word[1] == ':');

    /// <summary>
    /// Entries of the folder named by the word up to its last separator, matching the rest.
    /// "src/Ide" lists src and matches "Ide"; folders get a trailing separator so the next level can follow.
    /// </summary>
    public static List<CompletionItem> CompletePath(string word, string cwd, ShellKind shell, bool foldersOnly)
    {
        var cut = word.LastIndexOfAny(new[] { '/', '\\' });
        var folderPart = cut >= 0 ? word[..(cut + 1)] : "";
        var namePart = cut >= 0 ? word[(cut + 1)..] : word;

        var separator = folderPart.Contains('/') ? '/'
            : folderPart.Contains('\\') ? '\\'
            : shell == ShellKind.Posix ? '/' : '\\';

        var folder = ResolveFolder(folderPart, cwd, shell);
        if (folder is null || !Directory.Exists(folder))
        {
            return new List<CompletionItem>();
        }

        var showHidden = namePart.StartsWith('.');
        var found = new List<(FileSystemInfo Entry, int Score)>();
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options).Take(MaxDirectoryEntries))
            {
                var isFolder = entry is DirectoryInfo;
                if (foldersOnly && !isFolder)
                {
                    continue;
                }

                if (!showHidden && (entry.Name.StartsWith('.') || entry.Attributes.HasFlag(FileAttributes.Hidden)))
                {
                    continue;
                }

                var score = MatchScore(entry.Name, namePart);
                if (score >= 0)
                {
                    found.Add((entry, score));
                }
            }
        }
        catch (Exception)
        {
            return new List<CompletionItem>(); // unreadable folder
        }

        return found
            .OrderBy(x => x.Score)
            .ThenBy(x => x.Entry is DirectoryInfo ? 0 : 1)
            .ThenBy(x => x.Entry.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxItems)
            .Select(x =>
            {
                var isFolder = x.Entry is DirectoryInfo;
                var path = folderPart + x.Entry.Name + (isFolder ? separator.ToString() : "");
                return new CompletionItem(
                    x.Entry.Name + (isFolder ? separator.ToString() : ""),
                    CommandLine.Quote(path, shell),
                    isFolder ? CompletionKind.Folder : CompletionKind.File,
                    folderPart.Length > 0 ? folderPart : null);
            })
            .ToList();
    }

    private static string? ResolveFolder(string folderPart, string cwd, ShellKind shell)
    {
        if (folderPart.Length == 0)
        {
            return cwd;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (folderPart.StartsWith('~'))
        {
            return Path.Combine(home, folderPart[1..].TrimStart('/', '\\'));
        }

        // Git Bash writes drives as /d/...
        if (shell == ShellKind.Posix && OperatingSystem.IsWindows()
            && folderPart.Length >= 3 && folderPart[0] == '/' && char.IsLetter(folderPart[1]) && folderPart[2] == '/')
        {
            return $"{char.ToUpperInvariant(folderPart[1])}:\\{folderPart[3..]}";
        }

        try
        {
            return Path.GetFullPath(folderPart, cwd);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
