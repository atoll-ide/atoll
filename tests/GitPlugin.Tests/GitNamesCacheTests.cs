using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GitPlugin.Core;
using Xunit;

namespace GitPlugin.Tests;

/// <summary>Branch, remote and tag names the git plugin gives to terminal completion.</summary>
public sealed class GitNamesCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-names-{Guid.NewGuid():N}");

    public GitNamesCacheTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "src"));
        File.WriteAllText(Path.Combine(_dir, "readme.txt"), "hello");
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal); // git objects are read-only
        }

        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task GitNamesCache_ReadsRealRepository()
    {
        var git = new GitClient(_dir);
        try
        {
            await git.RunAsync(new[] { "init", "-q", "-b", "main" });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return; // git is not installed
        }

        await git.RunAsync(new[] { "config", "user.name", "Test" });
        await git.RunAsync(new[] { "config", "user.email", "test@example.com" });
        await git.StageAllAsync();
        await git.CommitAsync("first");
        await git.CreateBranchAsync("feature/x");
        await git.RunAsync(new[] { "tag", "v1" });
        await git.RunAsync(new[] { "remote", "add", "origin", "https://example.com/repo.git" });

        var names = await new GitNamesCache().GetAsync(Path.Combine(_dir, "src"));

        Assert.Equal(new[] { "feature/x", "main" }, names.Branches.OrderBy(b => b));
        Assert.Equal(new[] { "origin" }, names.Remotes);
        Assert.Equal(new[] { "v1" }, names.Tags);

        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal); // git objects are read-only
        }
    }
}

/// <summary>docs/SECURITY.md, S3: a terminal in a folder from elsewhere gets no branch names rather than a git started there.</summary>
public sealed class GitNamesTrustTests
{
    [Fact]
    public async Task An_untrusted_folder_gets_no_names_and_no_git()
    {
        var asked = new List<string>();
        var cache = new GitNamesCache(folder =>
        {
            asked.Add(folder);
            return false;
        });

        // The repository of this source tree: git would find names here if it ran.
        var names = await cache.GetAsync(AppContext.BaseDirectory);

        Assert.Same(Atoll.Core.Terminal.GitNames.None, names);
        Assert.Equal([AppContext.BaseDirectory], asked);
    }
}
