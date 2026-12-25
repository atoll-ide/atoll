using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Atoll.Core.Plugins;

/// <summary>A picture of a plugin at work, from the catalog. It lies next to index.json, not in the plugin's package.</summary>
/// <param name="Url">Where to fetch it.</param>
/// <param name="Sha256">From the signed index: a picture that differs is not shown.</param>
/// <param name="Caption">In the UI language.</param>
public sealed record CatalogScreenshot(string Url, string Sha256, string Caption);

/// <summary>
/// Fetches screenshots when a plugin's page is open, and keeps them: a picture is fetched once. Anything wrong — no
/// internet, another checksum, not a PNG or WebP, too large — means no picture, never an error for the user.
/// </summary>
public sealed class PluginScreenshots
{
    public const long MaxBytes = 1 << 20;

    /// <summary>Of one side. A small file can unpack into gigabytes of pixels.</summary>
    public const int MaxPixels = 4096;

    /// <summary>More of one plugin are not read from the index.</summary>
    public const int MaxCount = 6;

    private readonly string _folder;
    private readonly Func<string, CancellationToken, Task<Stream>> _open;

    /// <param name="folder">Where pictures are kept, named by their checksum.</param>
    public PluginScreenshots(string folder, Func<string, CancellationToken, Task<Stream>> open)
    {
        _folder = folder;
        _open = open;
    }

    /// <summary>The picture's bytes, checked, or null.</summary>
    /// <exception cref="OperationCanceledException">Cancelled by the caller.</exception>
    public async Task<byte[]?> GetAsync(CatalogScreenshot screenshot, CancellationToken cancellationToken)
    {
        var file = Path.Combine(_folder, screenshot.Sha256);
        try
        {
            if (File.Exists(file) && new FileInfo(file).Length <= MaxBytes)
            {
                var kept = await File.ReadAllBytesAsync(file, cancellationToken);
                if (IsGood(kept, screenshot.Sha256))
                {
                    return kept;
                }
            }

            byte[] bytes;
            await using (var stream = await _open(screenshot.Url, cancellationToken))
            {
                bytes = await ReadAsync(stream, cancellationToken);
            }

            if (!IsGood(bytes, screenshot.Sha256))
            {
                return null;
            }

            await KeepAsync(file, bytes);
            return bytes;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null; // offline, 404, a timeout, a file in use: the page works without pictures
        }
    }

    /// <summary>Deletes kept pictures that the catalog does not have any more.</summary>
    public void Forget(IEnumerable<CatalogEntry> current)
    {
        var known = current.SelectMany(e => e.Screenshots).Select(s => s.Sha256).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in Directory.Exists(_folder) ? Directory.GetFiles(_folder) : [])
            {
                if (!known.Contains(Path.GetFileName(file)))
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Next time.
        }
    }

    private async Task KeepAsync(string file, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            var temporary = $"{file}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(temporary, bytes, CancellationToken.None);
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not kept: fetched again next time.
        }
    }

    private static async Task<byte[]> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var result = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (result.Length + read > MaxBytes)
            {
                throw new InvalidDataException("the picture is too large");
            }

            result.Write(buffer, 0, read);
        }

        return result.ToArray();
    }

    private static bool IsGood(byte[] bytes, string sha256) =>
        Convert.ToHexString(SHA256.HashData(bytes)).Equals(sha256, StringComparison.OrdinalIgnoreCase)
        && SizeOf(bytes) is { Width: > 0 and <= MaxPixels, Height: > 0 and <= MaxPixels };

    /// <summary>Width and height from the header of a PNG or a still WebP, without unpacking; null for anything else.</summary>
    public static (int Width, int Height)? SizeOf(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 24 && data[..8].SequenceEqual(PngSignature) && data.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            return (BinaryPrimitives.ReadInt32BigEndian(data[16..]), BinaryPrimitives.ReadInt32BigEndian(data[20..]));
        }

        if (data.Length < 30 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return null;
        }

        var kind = data.Slice(12, 4);
        if (kind.SequenceEqual("VP8L"u8) && data[20] == 0x2F)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..]);
            return ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }

        if (kind.SequenceEqual("VP8 "u8) && data.Slice(23, 3).SequenceEqual(new byte[] { 0x9D, 0x01, 0x2A }))
        {
            return (BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) & 0x3FFF);
        }

        if (kind.SequenceEqual("VP8X"u8))
        {
            return ((data[24] | data[25] << 8 | data[26] << 16) + 1, (data[27] | data[28] << 8 | data[29] << 16) + 1);
        }

        return null;
    }

    private static ReadOnlySpan<byte> PngSignature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
}
