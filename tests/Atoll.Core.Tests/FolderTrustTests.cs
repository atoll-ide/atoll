using Atoll.Core.Settings;
using Xunit;

namespace Atoll.Core.Tests;

/// <summary>docs/SECURITY.md, S3: which folders may run their own code.</summary>
public sealed class FolderTrustTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-trust-" + Guid.NewGuid().ToString("N"));

    public FolderTrustTests() => Directory.CreateDirectory(Path.Combine(_root, "work", "app", "src"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void A_trusted_folder_covers_what_is_below_it_and_nothing_next_to_it()
    {
        var settings = new AppSettings { TrustMigrated = true };
        var work = Path.Combine(_root, "work");
        settings.Trust(work + Path.DirectorySeparatorChar);

        Assert.True(settings.IsTrusted(work));
        Assert.True(settings.IsTrusted(Path.Combine(work, "app", "src", "a.cs")));
        Assert.False(settings.IsTrusted(work + "-other"));
        Assert.False(settings.IsTrusted(_root));
        Assert.False(settings.IsTrusted(Path.Combine(work, "..", "elsewhere")));

        settings.Trust(Path.Combine(work, "app")); // already covered
        Assert.Single(settings.TrustedFolders);
    }

    [Fact]
    public void Untrusting_a_folder_takes_its_trusted_subfolders_too()
    {
        var settings = new AppSettings { TrustMigrated = true };
        var app = Path.Combine(_root, "work", "app");
        settings.Trust(app);
        settings.Trust(Path.Combine(_root, "other"));

        settings.Untrust(Path.Combine(_root, "work"));

        Assert.False(settings.IsTrusted(app));
        Assert.True(settings.IsTrusted(Path.Combine(_root, "other")));
    }

    [Fact]
    public void Folders_used_before_trust_existed_become_trusted_once()
    {
        var app = Path.Combine(_root, "work", "app");
        var settings = new AppSettings { RecentFolders = [app, Path.Combine(_root, "gone")], LastFolder = app };

        settings.MigrateTrust();
        settings.Untrust(app);
        settings.MigrateTrust(); // only once: a later untrust stays

        Assert.True(settings.TrustMigrated);
        Assert.False(settings.IsTrusted(app));
        Assert.False(settings.IsTrusted(Path.Combine(_root, "gone"))); // not there any more: not trusted
    }

    [Fact]
    public void A_broken_path_is_not_trusted() =>
        Assert.False(new AppSettings { TrustedFolders = [_root] }.IsTrusted("C:\0bad"));
}
