using System.Buffers.Binary;
using System.Security.Cryptography;
using Atoll.Core.Plugins;

namespace Atoll.Core.Tests;

/// <summary>Screenshots of the catalog: only the pictures the signed index names, and never an error for the user.</summary>
public sealed class PluginScreenshotsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-shots-" + Guid.NewGuid().ToString("N"));
    private int _fetched;

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>The header of a PNG is all that is read here.</summary>
    private static byte[] Png(int width, int height, int length = 64)
    {
        var bytes = new byte[length];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        return bytes;
    }

    private static CatalogScreenshot Shot(byte[] bytes) => new("https://example.com/a.png", Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), "");

    private PluginScreenshots Source(byte[]? served) => new(_root, (_, _) =>
    {
        _fetched++;
        return served is null ? throw new HttpRequestException("offline") : Task.FromResult<Stream>(new MemoryStream(served));
    });

    private static Task<byte[]?> Get(PluginScreenshots source, CatalogScreenshot shot) => source.GetAsync(shot, CancellationToken.None);

    [Fact]
    public async Task A_picture_is_fetched_once_and_works_offline_after_that()
    {
        var picture = Png(800, 500);

        Assert.Equal(picture, await Get(Source(picture), Shot(picture)));
        Assert.Equal(picture, await Get(Source(null), Shot(picture)));

        Assert.Equal(1, _fetched);
    }

    [Fact]
    public async Task A_kept_file_that_was_changed_is_fetched_again()
    {
        var picture = Png(800, 500);
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(Path.Combine(_root, Shot(picture).Sha256), Png(1, 1));

        Assert.Equal(picture, await Get(Source(picture), Shot(picture)));
        Assert.Equal(picture, File.ReadAllBytes(Path.Combine(_root, Shot(picture).Sha256)));
    }

    [Fact]
    public async Task Another_picture_than_the_index_names_is_not_shown_and_not_kept()
    {
        Assert.Null(await Get(Source(Png(801, 500)), Shot(Png(800, 500))));
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public async Task What_is_not_a_picture_or_is_too_large_is_not_shown()
    {
        foreach (var bytes in new[] { "<svg onload='x'/>"u8.ToArray(), Png(PluginScreenshots.MaxPixels + 1, 10), Png(0, 10), Png(10, 10, (int)PluginScreenshots.MaxBytes + 1), [] })
        {
            Assert.Null(await Get(Source(bytes), Shot(bytes)));
        }

        Assert.Null(await Get(Source(null), Shot(Png(5, 5))));
    }

    [Fact]
    public async Task Leaving_the_page_cancels()
    {
        using var left = new CancellationTokenSource();
        var source = new PluginScreenshots(_root, async (_, token) =>
        {
            left.Cancel();
            await Task.Delay(Timeout.Infinite, token);
            return Stream.Null;
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.GetAsync(Shot(Png(5, 5)), left.Token));
    }

    [Fact]
    public void The_size_is_read_from_the_header()
    {
        Assert.Equal((800, 500), PluginScreenshots.SizeOf(Png(800, 500)));

        // Lossless WebP: 14 bits of width - 1, then 14 bits of height - 1.
        var webp = new byte[32];
        "RIFF"u8.CopyTo(webp);
        "WEBPVP8L"u8.CopyTo(webp.AsSpan(8));
        webp[20] = 0x2F;
        BinaryPrimitives.WriteUInt32LittleEndian(webp.AsSpan(21), 1239u | 759u << 14);
        Assert.Equal((1240, 760), PluginScreenshots.SizeOf(webp));
        Assert.Null(PluginScreenshots.SizeOf("GIF89a..............................."u8));
    }

    [Fact]
    public async Task Pictures_the_catalog_dropped_are_deleted()
    {
        var (kept, dropped) = (Png(1, 2), Png(3, 4));
        await Get(Source(kept), Shot(kept));
        await Get(Source(dropped), Shot(dropped));
        var entry = PluginCatalog.Parse($$"""{ "plugins": [ { "id": "a", "url": "a.zip", "sha256": "{{Shot(kept).Sha256}}", "screenshots": [ { "file": "s/a.png", "sha256": "{{Shot(kept).Sha256}}" } ] } ] }""", "https://example.com/index.json");

        Source(null).Forget(entry);

        Assert.Equal([Shot(kept).Sha256], Directory.GetFiles(_root).Select(Path.GetFileName));
    }

    [Fact]
    public void The_index_can_only_name_files_next_to_it()
    {
        var sha = new string('a', 64);
        var shots = string.Join(",", new[] { "screenshots/a/ok.webp", "https://evil.example/a.webp", "../../other/a.webp", "/a.webp", "file:///c:/a.png" }.Select(f => $$"""{ "file": "{{f}}", "sha256": "{{sha}}", "caption": "C" }"""));

        var entry = PluginCatalog.Parse($$"""{ "plugins": [ { "id": "a", "url": "a.zip", "sha256": "{{sha}}", "screenshots": [ {{shots}}, { "file": "no-sum.webp" } ] } ] }""", "https://example.com/plugins/index.json").Single();

        Assert.Equal([new CatalogScreenshot("https://example.com/plugins/screenshots/a/ok.webp", sha, "C")], entry.Screenshots);
    }
}
