using System.Net;
using System.Security.Cryptography;
using System.Text;
using Atoll.Core.Plugins;

namespace Atoll.Core.Tests;

public sealed class CatalogSignatureTests : IDisposable
{
    private const string IndexUrl = "https://example.org/plugins/index.json";

    private const string Index = """
        { "format": 1, "plugins": [ { "id": "lang-demo", "name": "Demo", "version": "1.0.0", "url": "lang-demo-1.0.0.zip",
          "sha256": "0000000000000000000000000000000000000000000000000000000000000000", "size": 1 } ] }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-sig-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose()
    {
        _key.Dispose();
        _otherKey.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private IReadOnlyList<string> Trusted => [CatalogSignature.PublicKeyText(_key)];

    /// <summary>A "web" serving the given files; anything else is a 404.</summary>
    private PluginCatalog Remote(Dictionary<string, byte[]> files) =>
        new(Path.Combine(_root, "cache"), (url, _) => files.TryGetValue(url, out var bytes)
            ? Task.FromResult<Stream>(new MemoryStream(bytes))
            : throw new HttpRequestException("Not Found", null, HttpStatusCode.NotFound), Trusted);

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public async Task A_signed_remote_catalog_is_read()
    {
        var index = Bytes(Index);
        var catalog = Remote(new() { [IndexUrl] = index, [IndexUrl + ".sig"] = Bytes(CatalogSignature.Create(index, _key)) });

        var read = await catalog.RefreshAsync(IndexUrl, CancellationToken.None);
        Assert.True(read.Signed);
        Assert.Equal("lang-demo", Assert.Single(read.Plugins).Id);
    }

    [Fact]
    public async Task An_unsigned_remote_catalog_is_refused()
    {
        var catalog = Remote(new() { [IndexUrl] = Bytes(Index) });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => catalog.RefreshAsync(IndexUrl, CancellationToken.None));
        Assert.Contains("не подписан", error.Message);
    }

    [Fact]
    public async Task A_catalog_changed_after_signing_is_refused()
    {
        var signature = Bytes(CatalogSignature.Create(Bytes(Index), _key));
        var changed = Bytes(Index.Replace("1.0.0", "6.6.6"));
        var catalog = Remote(new() { [IndexUrl] = changed, [IndexUrl + ".sig"] = signature });

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => catalog.RefreshAsync(IndexUrl, CancellationToken.None));
        Assert.Contains("не сходится", error.Message);
    }

    [Fact]
    public async Task A_catalog_signed_by_another_key_is_refused()
    {
        var index = Bytes(Index);
        var catalog = Remote(new() { [IndexUrl] = index, [IndexUrl + ".sig"] = Bytes(CatalogSignature.Create(index, _otherKey)) });

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => catalog.RefreshAsync(IndexUrl, CancellationToken.None));
        Assert.Contains("незнакомым ключом", error.Message);
    }

    [Fact]
    public async Task A_broken_signature_file_is_refused()
    {
        var catalog = Remote(new() { [IndexUrl] = Bytes(Index), [IndexUrl + ".sig"] = Bytes("not json") });
        await Assert.ThrowsAsync<InvalidDataException>(() => catalog.RefreshAsync(IndexUrl, CancellationToken.None));
    }

    [Fact]
    public async Task A_local_folder_may_be_unsigned_but_not_wrongly_signed()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "index.json");
        File.WriteAllText(path, Index);
        var catalog = new PluginCatalog(Path.Combine(_root, "cache"), trustedKeys: Trusted);

        var unsigned = await catalog.RefreshAsync(path, CancellationToken.None);
        Assert.False(unsigned.Signed);

        File.WriteAllText(path + ".sig", CatalogSignature.Create(Bytes(Index), _otherKey));
        await Assert.ThrowsAsync<InvalidDataException>(() => catalog.RefreshAsync(path, CancellationToken.None));

        File.WriteAllText(path + ".sig", CatalogSignature.Create(File.ReadAllBytes(path), _key));
        Assert.True((await catalog.RefreshAsync(path, CancellationToken.None)).Signed);
    }

    [Fact]
    public void A_build_without_keys_says_so()
    {
        var index = Bytes(Index);
        Assert.Equal("в этой сборке IDE нет ключа каталога", CatalogSignature.Verify(index, CatalogSignature.Create(index, _key), []));
    }
}
