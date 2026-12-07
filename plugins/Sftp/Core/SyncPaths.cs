using System;
using System.IO;
using Atoll.Core.Localization;

namespace SftpPlugin.Core;

/// <summary>
/// Paths inside a synced folder: relative, with "/" between parts, the same on both sides.
/// A name from the server is never trusted: "..", drive letters or "\" could write outside the folder.
/// </summary>
public static class SyncPaths
{
    /// <summary>Extension of files being downloaded; skipped by the local scan.</summary>
    public const string TempSuffix = ".ide-sync.tmp";

    private static readonly char[] Forbidden = ['\\', ':', '*', '?', '"', '<', '>', '|', '\0'];

    /// <summary>True for "a/b.txt"; false for "", "/a", "a//b", "../a", "a/./b", "c:x", "a\b".</summary>
    public static bool IsSafe(string relativePath)
    {
        if (relativePath.Length == 0 || relativePath.IndexOfAny(Forbidden) >= 0)
        {
            return false;
        }

        foreach (var part in relativePath.Split('/'))
        {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' '))
            {
                return false; // Windows drops trailing dots and spaces: "a." would be "a"
            }

            foreach (var c in part)
            {
                if (c < 32)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Full local path of a relative one; throws if it is not <see cref="IsSafe"/>.</summary>
    public static string ToLocal(string root, string relativePath)
    {
        if (!IsSafe(relativePath))
        {
            throw new ArgumentException(L.T("sftp.badPath", "invalid path: {0}", relativePath), nameof(relativePath));
        }

        return Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>"a\b.txt" → "a/b.txt".</summary>
    public static string FromLocal(string root, string fullPath) =>
        Path.GetRelativePath(root, fullPath).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>Remote root + relative path: "/var/www" + "a/b.txt" → "/var/www/a/b.txt".</summary>
    public static string ToRemote(string remoteRoot, string relativePath)
    {
        var root = remoteRoot.Replace('\\', '/').TrimEnd('/');
        return relativePath.Length == 0 ? (root.Length == 0 ? "/" : root) : root + "/" + relativePath;
    }
}
