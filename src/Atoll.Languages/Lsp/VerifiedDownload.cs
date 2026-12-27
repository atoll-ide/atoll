using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;

namespace Atoll.Languages.Lsp;

/// <summary>
/// Downloads checked against a known SHA-256 and unpacking of .zip / .tar.gz archives, for the IDE's
/// Node.js and for language servers published as ready-made programs.
/// </summary>
public static class VerifiedDownload
{
    /// <summary>The shared client: a generic name, nothing about the user.</summary>
    [Atoll.Core.PluginApi]
    public static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient(Atoll.Core.Network.IdeProxy.CreateHandler()) { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("IDE-language-tools/0.1");
        return http;
    }

    /// <summary>Lower-case hex SHA-256 of a file.</summary>
    public static async Task<string> Sha256Async(string path, CancellationToken cancellationToken)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken)).ToLowerInvariant();
    }

    /// <summary>
    /// Lower-case hex hash of a file: SHA-512 when the expected hash has 128 characters (what .NET's release
    /// metadata publishes), SHA-256 otherwise.
    /// </summary>
    public static async Task<string> HashAsync(string path, int expectedLength, CancellationToken cancellationToken)
    {
        if (expectedLength != 128)
        {
            return await Sha256Async(path, cancellationToken);
        }

        await using var file = File.OpenRead(path);
        return Convert.ToHexString(await SHA512.HashDataAsync(file, cancellationToken)).ToLowerInvariant();
    }

    /// <summary>
    /// Downloads <paramref name="url"/> to <paramref name="path"/> and checks it (SHA-256, or SHA-512 for a 128-character hash). Returns an error, or null;
    /// on a mismatch the file is deleted.
    /// </summary>
    /// <param name="progress">Bytes received so far, reported about every 256 KB.</param>
    public static async Task<string?> DownloadAsync(HttpClient http, string url, string expectedSha256, string path,
        CancellationToken cancellationToken, IProgress<long>? progress = null)
    {
        await using (var download = await http.GetStreamAsync(url, cancellationToken))
        await using (var file = File.Create(path))
        {
            if (progress is null)
            {
                await download.CopyToAsync(file, cancellationToken);
            }
            else
            {
                var buffer = new byte[81920];
                long total = 0, reported = 0;
                int read;
                while ((read = await download.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    total += read;
                    if (total - reported >= 256 * 1024)
                    {
                        reported = total;
                        progress.Report(total);
                    }
                }

                progress.Report(total);
            }
        }

        if (await HashAsync(path, expectedSha256.Trim().Length, cancellationToken) != expectedSha256.Trim().ToLowerInvariant())
        {
            File.Delete(path);
            return L.T("download.checksumMismatch", "the archive is damaged or was replaced: the checksum does not match");
        }

        return null;
    }

    /// <summary>What a download is, by the end of its name (the URL path without the query).</summary>
    public static ArchiveKind KindOf(string nameOrUrl)
    {
        var name = nameOrUrl.Split('?', '#')[0];
        // A Python wheel (.whl, PEP 427) and a VS Code extension (.vsix, Open Packaging Conventions) are zip archives.
        return name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".whl", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".vsix", StringComparison.OrdinalIgnoreCase) ? ArchiveKind.Zip
            : name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase) ? ArchiveKind.TarGz
            : ArchiveKind.File;
    }

    /// <summary>
    /// Unpacks an archive into <paramref name="target"/> (created). An archive with one top folder and
    /// nothing else is unpacked without that folder. Entries leading outside the target are refused by
    /// the .NET extractors. A bare file is copied as <paramref name="fileName"/>.
    /// </summary>
    public static void Unpack(string archive, ArchiveKind kind, string target, string fileName,
        System.Collections.Generic.IReadOnlyList<string>? exclude = null)
    {
        var unpacking = target + ".unpacking";
        if (Directory.Exists(unpacking))
        {
            Directory.Delete(unpacking, recursive: true);
        }

        Directory.CreateDirectory(unpacking);
        try
        {
            switch (kind)
            {
                case ArchiveKind.Zip when exclude is { Count: > 0 }:
                    ExtractZipExcept(archive, unpacking, exclude);
                    break;
                case ArchiveKind.Zip:
                    ZipFile.ExtractToDirectory(archive, unpacking);
                    break;
                case ArchiveKind.TarGz:
                    using (var file = File.OpenRead(archive))
                    using (var gzip = new GZipStream(file, CompressionMode.Decompress))
                    {
                        if (exclude is { Count: > 0 })
                        {
                            ExtractTarExcept(gzip, unpacking, exclude);
                        }
                        else
                        {
                            TarFile.ExtractToDirectory(gzip, unpacking, overwriteFiles: false);
                        }
                    }

                    break;
                default:
                    File.Copy(archive, Path.Combine(unpacking, fileName));
                    break;
            }

            var entries = Directory.GetFileSystemEntries(unpacking);
            var root = entries.Length == 1 && Directory.Exists(entries[0]) ? entries[0] : unpacking;

            Directory.CreateDirectory(target);
            ReplaceOldFiles(target, Directory.GetFileSystemEntries(root).Select(Path.GetFileName).ToList()!);
            foreach (var entry in Directory.GetFileSystemEntries(root))
            {
                var destination = Path.Combine(target, Path.GetFileName(entry));
                MoveSoon(entry, destination);
            }
        }
        finally
        {
            if (Directory.Exists(unpacking))
            {
                try { Directory.Delete(unpacking, recursive: true); } catch (IOException) { }
            }
        }
    }

    /// <summary>
    /// Moves a freshly unpacked file or folder. An antivirus scanning the new files (Windows Defender does,
    /// right after they are written) holds them for a moment, and moving a folder of thousands of files then
    /// fails with "access denied": the move is tried again for a few seconds, and in the end the folder is
    /// copied instead (a copy only needs to read the files).
    /// </summary>
    public static void MoveSoon(string source, string destination)
    {
        var isFolder = Directory.Exists(source);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (isFolder)
                {
                    Directory.Move(source, destination);
                }
                else
                {
                    File.Move(source, destination);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 8)
            {
                System.Threading.Thread.Sleep(150 * attempt);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!isFolder)
                {
                    File.Copy(source, destination);
                    return;
                }

                CopyFolder(source, destination);
                return; // the source is in the temporary folder, which is deleted afterwards
            }
        }
    }

    private static void CopyFolder(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (var folder in Directory.GetDirectories(source))
        {
            CopyFolder(folder, Path.Combine(destination, Path.GetFileName(folder)));
        }
    }

    /// <summary>
    /// Moves the old copies of the new entries out of the way, all or none: a file in use (a server still
    /// running from these files) fails the move, and then nothing is touched. Deleting in place stopped
    /// half-way and left a broken server behind.
    /// </summary>
    private static void ReplaceOldFiles(string target, System.Collections.Generic.IReadOnlyList<string> names)
    {
        var trash = target + ".old";
        if (Directory.Exists(trash))
        {
            Directory.Delete(trash, recursive: true);
        }

        var moved = new System.Collections.Generic.List<(string From, string To)>();
        try
        {
            foreach (var name in names)
            {
                var path = Path.Combine(target, name);
                if (!Directory.Exists(path) && !File.Exists(path))
                {
                    continue;
                }

                Directory.CreateDirectory(trash);
                var to = Path.Combine(trash, name);
                if (Directory.Exists(path))
                {
                    Directory.Move(path, to);
                }
                else
                {
                    File.Move(path, to);
                }

                moved.Add((path, to));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (var (from, to) in moved)
            {
                try
                {
                    if (Directory.Exists(to)) Directory.Move(to, from); else File.Move(to, from);
                }
                catch (Exception back) when (back is IOException or UnauthorizedAccessException)
                {
                    // leave it in .old; the next install tries again
                }
            }

            throw new IOException(L.T("download.filesInUse.1", "the server's files are in use by a running process (perhaps a server left from the previous IDE run).") +
                                  L.T("download.filesInUse.2", "Close it or restart the computer and install again"), ex);
        }

        if (Directory.Exists(trash))
        {
            try { Directory.Delete(trash, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The full path of an archive entry inside the folder, or null when it would land outside it.</summary>
    private static string? Inside(string folder, string entryName)
    {
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, entryName));
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private static void ExtractZipExcept(string archive, string folder, System.Collections.Generic.IReadOnlyList<string> exclude)
    {
        using var zip = ZipFile.OpenRead(archive);
        foreach (var entry in zip.Entries)
        {
            if (Atoll.Core.Languages.ArchiveServer.IsExcluded(entry.FullName, exclude) || Inside(folder, entry.FullName) is not { } path)
            {
                continue;
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(path);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
        }
    }

    private static void ExtractTarExcept(Stream stream, string folder, System.Collections.Generic.IReadOnlyList<string> exclude)
    {
        using var reader = new TarReader(stream);
        while (reader.GetNextEntry() is { } entry)
        {
            if (Atoll.Core.Languages.ArchiveServer.IsExcluded(entry.Name, exclude) || Inside(folder, entry.Name) is not { } path)
            {
                continue;
            }

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(path);
            }
            else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                entry.ExtractToFile(path, overwrite: true);
            }
        }
    }
}

public enum ArchiveKind
{
    Zip,
    TarGz,
    File,
}
