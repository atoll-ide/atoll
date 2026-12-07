using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Terminal;
using Atoll.Sdk;

namespace GitPlugin.Core;

/// <summary>
/// Branches, remotes and tags for terminal completion, per repository, kept for a few seconds:
/// typing a branch name asks for completions on every key, git is asked once.
/// </summary>
public sealed class GitNamesCache : ITerminalGitNames
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<string, (DateTime Time, Task<GitNames> Names)> _byRepository = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<string?>> _rootByFolder = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, bool> _isTrusted;

    /// <param name="isTrusted">
    /// Whether git may run in a folder (docs/SECURITY.md, S3): a terminal in a folder from elsewhere gets no
    /// branch names rather than a git started there. Null: every folder.
    /// </param>
    public GitNamesCache(Func<string, bool>? isTrusted = null) => _isTrusted = isTrusted ?? (_ => true);

    public async Task<GitNames> GetAsync(string folder, CancellationToken cancellationToken = default)
    {
        if (!_isTrusted(folder))
        {
            return GitNames.None;
        }

        try
        {
            var root = await _rootByFolder.GetOrAdd(folder, f => GitClient.FindRepositoryRootAsync(f));
            if (root is null)
            {
                return GitNames.None;
            }

            if (_byRepository.TryGetValue(root, out var cached) && DateTime.UtcNow - cached.Time < Lifetime)
            {
                return await cached.Names;
            }

            var task = LoadAsync(root);
            _byRepository[root] = (DateTime.UtcNow, task);
            return await task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return GitNames.None; // no git, broken repository: just no names
        }
    }

    /// <summary>Forget everything, e.g. after a commit or branch switch made in the IDE.</summary>
    public void Invalidate()
    {
        _byRepository.Clear();
        _rootByFolder.Clear();
    }

    private static async Task<GitNames> LoadAsync(string root)
    {
        var git = new GitClient(root);
        var branches = await git.GetBranchesAsync();
        var remotes = await git.RunAsync(new[] { "remote" });
        var tags = await git.RunAsync(new[] { "tag", "--list", "--sort=-creatordate" });

        static string[] Lines(GitResult r) => r.Success
            ? r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : Array.Empty<string>();

        return new GitNames(
            branches.Where(b => !b.IsRemote).Select(b => b.Name).ToList(),
            branches.Where(b => b.IsRemote).Select(b => b.Name).ToList(),
            Lines(remotes),
            Lines(tags));
    }
}
