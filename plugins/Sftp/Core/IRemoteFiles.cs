using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Files;

namespace SftpPlugin.Core;

/// <summary>
/// One connection to the server (SFTP or FTPS), already inside the remote root folder: all paths are
/// relative, with "/". One operation at a time; parallel transfers open several connections.
/// </summary>
public interface IRemoteFiles : IAsyncDisposable
{
    /// <summary>
    /// How exactly the server reports times. Plain FTP LIST may give only minutes; SFTP and MLSD give seconds.
    /// A remote time is "the same" as in the base if it is closer than this.
    /// </summary>
    TimeSpan TimePrecision { get; }

    /// <summary>All files under the root except excluded ones (excluded folders are not entered).</summary>
    Task<Dictionary<string, FileState>> ListAsync(IgnoreRules rules, CancellationToken cancellation);

    /// <summary>The file's state now, or null if there is none.</summary>
    Task<FileState?> StatAsync(string path, CancellationToken cancellation);

    /// <summary>Writes the file (creating its folders) and returns its state as the server reports it afterwards.</summary>
    Task<FileState> UploadAsync(string path, Stream content, CancellationToken cancellation);

    Task DownloadAsync(string path, Stream destination, CancellationToken cancellation);

    /// <summary>Deletes the file; a file that is already gone is not an error.</summary>
    Task DeleteAsync(string path, CancellationToken cancellation);
}

/// <summary>Opens connections for one sync profile.</summary>
public interface IRemoteConnector
{
    Task<IRemoteFiles> ConnectAsync(CancellationToken cancellation);
}

/// <summary>The server refused the password or key: the UI asks for it again.</summary>
public sealed class LoginFailedException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>A file or folder seen while browsing the server.</summary>
public sealed record RemoteEntry(string Name, bool IsDirectory, long Size);

/// <summary>
/// Browsing anywhere on the server (not only inside the sync folder): for choosing the folder and the
/// exclusions in the profile dialog. Implemented by the SFTP and FTPS connections.
/// </summary>
public interface IRemoteBrowser
{
    /// <summary>Absolute path of the folder the connection started in (the login folder, if the profile has none).</summary>
    string Root { get; }

    /// <summary>Folders first, then files, by name; links to folders count as folders.</summary>
    Task<IReadOnlyList<RemoteEntry>> ListFolderAsync(string absolutePath, CancellationToken cancellation);
}

public static class RemoteBrowsing
{
    /// <summary>Folders first, then files; by name, ignoring case.</summary>
    public static IReadOnlyList<RemoteEntry> Sorted(IEnumerable<RemoteEntry> entries) =>
        System.Linq.Enumerable.ToList(
            System.Linq.Enumerable.ThenBy(
                System.Linq.Enumerable.OrderBy(entries, e => e.IsDirectory ? 0 : 1),
                e => e.Name, StringComparer.OrdinalIgnoreCase));

    /// <summary>"/var/www/site" + "/var/www/site/wp-content/uploads" → "wp-content/uploads"; null if outside.</summary>
    public static string? Relative(string root, string absolute)
    {
        var r = root.TrimEnd('/');
        var a = absolute.TrimEnd('/');
        if (a == r)
        {
            return "";
        }

        return a.StartsWith(r + "/", StringComparison.Ordinal) ? a[(r.Length + 1)..] : null;
    }

    /// <summary>The folder above: "/var/www" → "/var", "/var" → "/", "/" → null.</summary>
    public static string? Parent(string absolute)
    {
        var a = absolute.TrimEnd('/');
        if (a.Length == 0)
        {
            return null;
        }

        var slash = a.LastIndexOf('/');
        return slash <= 0 ? "/" : a[..slash];
    }
}
