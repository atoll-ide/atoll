using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Atoll.Core.Files;

namespace SftpPlugin.Core;

/// <summary>The local side: the list of files with sizes and times, and their hashes.</summary>
public static class LocalFiles
{
    /// <summary>
    /// All files under <paramref name="root"/> except excluded ones. Excluded folders are not entered;
    /// links and junctions are not followed (they can loop or point outside the project).
    /// </summary>
    /// <param name="notSeen">
    /// Gets the relative paths of links and of folders that could not be read. What is under them is unknown, not
    /// deleted: a sync must leave it alone on the server too. The root itself has to be readable.
    /// </param>
    public static Dictionary<string, FileState> Scan(string root, IgnoreRules rules, CancellationToken cancellation = default, ICollection<string>? notSeen = null)
    {
        var result = new Dictionary<string, FileState>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            var folder = pending.Pop();
            var isRoot = ReferenceEquals(folder, root);
            var dir = new DirectoryInfo(folder);
            List<FileSystemInfo> entries;
            try
            {
                entries = [.. dir.EnumerateFileSystemInfos()];
            }
            catch (Exception ex) when (!isRoot && (ex is UnauthorizedAccessException or IOException))
            {
                notSeen?.Add(SyncPaths.FromLocal(root, dir.FullName));
                continue; // a folder we may not read: skip it, like Explorer does
            }

            foreach (var entry in entries)
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    notSeen?.Add(SyncPaths.FromLocal(root, entry.FullName));
                    continue;
                }

                var relative = SyncPaths.FromLocal(root, entry.FullName);
                var isDirectory = (entry.Attributes & FileAttributes.Directory) != 0;
                if (rules.IsIgnored(relative, isDirectory) || !SyncPaths.IsSafe(relative))
                {
                    continue;
                }

                if (isDirectory)
                {
                    pending.Push(entry.FullName);
                }
                else if (entry is FileInfo file && !file.Name.EndsWith(SyncPaths.TempSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    result[relative] = StateOf(file);
                }
            }
        }

        return result;
    }

    public static FileState StateOf(FileInfo file) =>
        new(file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero));

    /// <summary>SHA-256 of the file (hex, lower case). The file may be open in the editor meanwhile.</summary>
    public static string HashOf(string fullPath)
    {
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
