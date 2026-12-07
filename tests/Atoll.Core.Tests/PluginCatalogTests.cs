using System.Security.Cryptography;
using System.Text;
using Atoll.Core.Plugins;

namespace Atoll.Core.Tests;

/// <summary>The plugin catalog: index.json, links, download with a checksum, the copy for offline.</summary>
public sealed class PluginCatalogTests : IDisposable
{
    /// <summary>docs/SECURITY.md, S4: http could be changed on the way; an index from the internet cannot point at local files.</summary>
    [Fact]
    public void Packages_only_over_https_and_local_files_only_for_a_local_catalog()
    {
        const string sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var json = "{ \"plugins\": [" +
                   "{ \"id\": \"plain-http\", \"url\": \"http://example.com/a.zip\", \"sha256\": \"" + sha + "\" }," +
                   "{ \"id\": \"local-file\", \"url\": \"file:///C:/Users/u/evil.zip\", \"sha256\": \"" + sha + "\" }," +
                   "{ \"id\": \"good\", \"url\": \"good.zip\", \"sha256\": \"" + sha + "\" } ] }";

        var remote = PluginCatalog.Parse(json, "https://example.com/index.json");
        var plainRemote = PluginCatalog.Parse(json, "http://example.com/index.json");
        var local = PluginCatalog.Parse(json, Path.Combine(Path.GetTempPath(), "catalog", "index.json"));

        Assert.Equal(["good"], remote.Select(e => e.Id));
        Assert.Empty(plainRemote);
        Assert.Equal(["local-file", "good"], local.Select(e => e.Id));
    }

    [Fact]
    public async Task A_catalog_over_plain_http_is_refused()
    {
        var catalog = new PluginCatalog(Path.Combine(Path.GetTempPath(), "atoll-cat-" + Guid.NewGuid().ToString("N")));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => catalog.RefreshAsync("http://example.com/index.json", CancellationToken.None));

        Assert.Contains("https", error.Message);
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ide-cat-" + Guid.NewGuid().ToString("N"));

    public PluginCatalogTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static readonly string GoodSha = new('a', 64);

    [Fact]
    public void ReadsEntriesAndLeavesOutTheBadOnes()
    {
        var json = $$"""
            { "format": 1, "plugins": [
              { "id": "lang-php", "name": "PHP", "version": "1.2.0", "url": "https://github.com/o/r/releases/download/v1/lang-php.zip", "sha256": "{{GoodSha}}", "size": 1234 },
              { "id": "sftp", "name": "Сервер", "version": "0.9.0", "url": "sftp-0.9.0.zip", "sha256": "{{GoodSha.ToUpperInvariant()}}", "apiVersion": 1 },
              { "id": "no-sha", "url": "x.zip" },
              { "id": "Bad Id", "url": "x.zip", "sha256": "{{GoodSha}}" },
              { "id": "evil", "url": "javascript:alert(1)", "sha256": "{{GoodSha}}" },
              { "id": "lang-php", "url": "dup.zip", "sha256": "{{GoodSha}}" },
              "nonsense"
            ] }
            """;

        var entries = PluginCatalog.Parse(json, "https://raw.githubusercontent.com/o/plugins/main/index.json");

        Assert.Equal(["lang-php", "sftp"], entries.Select(e => e.Id));
        Assert.True(entries[0].IsLanguage);
        Assert.False(entries[1].IsLanguage);
        Assert.Equal(1234, entries[0].Size);
        Assert.Equal("https://raw.githubusercontent.com/o/plugins/main/sftp-0.9.0.zip", entries[1].Url); // next to the index
        Assert.Equal(GoodSha, entries[1].Sha256);
    }

    [Fact]
    public void NewerFormatOrNotACatalogIsExplained()
    {
        Assert.Contains("update the IDE", Assert.Throws<InvalidDataException>(() => PluginCatalog.Parse("""{ "format": 2, "plugins": [] }""", "x")).Message);
        Assert.Contains("no plugins list", Assert.Throws<InvalidDataException>(() => PluginCatalog.Parse("""{ "a": 1 }""", "x")).Message);
        Assert.Contains("not JSON", Assert.Throws<InvalidDataException>(() => PluginCatalog.Parse("<html>", "x")).Message);
    }

    [Fact]
    public async Task ACatalogInAFolderWorksAndStaysForOffline()
    {
        var package = Encoding.UTF8.GetBytes("pretend zip");
        var catalogFolder = Path.Combine(_root, "catalog");
        Directory.CreateDirectory(catalogFolder);
        File.WriteAllBytes(Path.Combine(catalogFolder, "lang-demo-1.0.0.zip"), package);
        var indexPath = Path.Combine(catalogFolder, "index.json");
        File.WriteAllText(indexPath, $$"""{ "plugins": [ { "id": "lang-demo", "version": "1.0.0", "url": "lang-demo-1.0.0.zip", "sha256": "{{Sha(package)}}", "size": {{package.Length}} } ] }""");

        var catalog = new PluginCatalog(Path.Combine(_root, "cache"));
        var index = await catalog.RefreshAsync(indexPath, CancellationToken.None);
        var entry = Assert.Single(index.Plugins);

        var downloaded = await catalog.DownloadAsync(entry, Path.Combine(_root, "downloads"), null, CancellationToken.None);
        Assert.Equal(package, File.ReadAllBytes(downloaded));

        File.Delete(indexPath); // "offline"
        var cached = new PluginCatalog(Path.Combine(_root, "cache")).Cached();
        Assert.NotNull(cached);
        Assert.Equal("lang-demo", Assert.Single(cached!.Plugins).Id);
        Assert.Equal(indexPath, cached.Source);
    }

    [Fact]
    public async Task AWrongOrTooBigFileIsRefusedAndDeleted()
    {
        var bytes = Encoding.UTF8.GetBytes("the real thing");
        var catalog = new PluginCatalog(Path.Combine(_root, "cache"), (_, _) => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes("something else"))));
        var downloads = Path.Combine(_root, "downloads");

        var wrong = new CatalogEntry("lang-demo", "Demo", "", "1.0.0", 1, true, "https://x/y.zip", Sha(bytes), 0);
        Assert.Contains("checksum", (await Assert.ThrowsAsync<InvalidDataException>(() =>
            catalog.DownloadAsync(wrong, downloads, null, CancellationToken.None))).Message);

        var tooBig = wrong with { Size = 3 };
        Assert.Contains("larger than", (await Assert.ThrowsAsync<InvalidDataException>(() =>
            catalog.DownloadAsync(tooBig, downloads, null, CancellationToken.None))).Message);

        Assert.Empty(Directory.GetFiles(downloads));
    }

    [Fact]
    public async Task NoInternetIsAMessageNotACrash()
    {
        var catalog = new PluginCatalog(Path.Combine(_root, "cache"), (_, _) => throw new HttpRequestException("No such host is known"));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => catalog.RefreshAsync("https://x/index.json", CancellationToken.None));

        Assert.Contains("could not get the plugin list", error.Message);
        Assert.Null(catalog.Cached());
    }

    [Theory]
    [InlineData("1.10.0", "1.9.2", 1)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("v2.0.0", "1.99", 1)]
    [InlineData("1.0.0-beta", "1.0.0", -1)]
    [InlineData("1.0.0", "1.0.0-rc.1", 1)]
    [InlineData("0.9.0", "0.10.0", -1)]
    public void ComparesVersionsAsNumbers(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(PluginCatalog.CompareVersions(a, b)));

    [Fact]
    public void PackageMustBeThePluginAndVersionTheCatalogPromised()
    {
        var entry = new CatalogEntry("lang-yaml", "YAML", "", "1.0.1", 1, true, "lang-yaml-1.0.1.zip", new string('0', 64), 2048);
        PackageInfo Package(string id, string version) => new(id, "YAML", version, 1, false, 3, 2048);

        Assert.Null(PluginCatalog.Mismatch(entry, Package("lang-yaml", "1.0.1")));
        Assert.Null(PluginCatalog.Mismatch(entry, Package("lang-yaml", "v1.0.1")));
        Assert.Contains("the catalog promised “lang-yaml”", PluginCatalog.Mismatch(entry, Package("lang-json", "1.0.1")));
        Assert.Contains("the archive has version 1.0.0, but the catalog promised 1.0.1", PluginCatalog.Mismatch(entry, Package("lang-yaml", "1.0.0")));
    }
}
