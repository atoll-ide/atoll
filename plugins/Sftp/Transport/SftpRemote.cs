using Atoll.Core.Security;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Files;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using SftpPlugin.Core;
using Atoll.Core.Localization;

namespace SftpPlugin.Transport;

/// <summary>SFTP through SSH.NET. The host key is checked before anything else is sent, the password included.</summary>
public sealed class SftpConnector : IRemoteConnector
{
    private readonly SyncProfile _profile;
    private readonly KnownHosts _knownHosts;
    private readonly ISecretStore _secrets;

    public SftpConnector(SyncProfile profile, KnownHosts knownHosts, ISecretStore secrets)
    {
        _profile = profile;
        _knownHosts = knownHosts;
        _secrets = secrets;
    }

    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    public async Task<IRemoteFiles> ConnectAsync(CancellationToken cancellation)
    {
        var secret = _secrets.Get(_profile.SecretKey);
        var client = new SftpClient(ConnectionInfoFor(_profile, secret))
        {
            OperationTimeout = TimeSpan.FromMinutes(2),
            KeepAliveInterval = TimeSpan.FromSeconds(30),
        };

        UntrustedServerException? untrusted = null;
        client.HostKeyReceived += (_, e) =>
        {
            var fingerprint = "SHA256:" + e.FingerPrintSHA256;
            var trust = _knownHosts.Check(_profile.ServerKey, fingerprint);
            e.CanTrust = trust == HostTrust.Trusted;
            if (!e.CanTrust)
            {
                untrusted = new UntrustedServerException(_profile.ServerKey, fingerprint, trust, L.T("sftp.keyInfo", "{0}, {1} bits", e.HostKeyName, e.KeyLength));
            }
        };

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(ConnectTimeout);
            await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            client.Dispose();
            if (untrusted is not null)
            {
                throw untrusted;
            }

            if (ex is SshAuthenticationException or SshPassPhraseNullOrEmptyException)
            {
                throw new LoginFailedException(Describe(ex), ex);
            }

            throw new IOException(Describe(ex), ex);
        }

        var root = _profile.RemoteRoot.Trim();
        if (!root.StartsWith('/'))
        {
            root = SyncPaths.ToRemote(client.WorkingDirectory, root.Trim('/'));
        }

        return new SftpRemote(client, root.TrimEnd('/'));
    }

    internal static ConnectionInfo ConnectionInfoFor(SyncProfile profile, string? secret)
    {
        AuthenticationMethod[] methods;
        if (profile.Auth == SyncAuth.Agent)
        {
            // Each key the agent holds is offered in turn; servers allow ~6 attempts, so keep the agent tidy.
            methods = [new PrivateKeyAuthenticationMethod(profile.User, AgentKeySource.All(SshAgentClient.Windows()))];
        }
        else if (profile.Auth == SyncAuth.PrivateKey)
        {
            var key = string.IsNullOrEmpty(secret) ? new PrivateKeyFile(profile.KeyFile) : new PrivateKeyFile(profile.KeyFile, secret);
            methods = [new PrivateKeyAuthenticationMethod(profile.User, key)];
        }
        else
        {
            // Many hosts accept the password only through "keyboard-interactive": answer its prompts with it too.
            var interactive = new KeyboardInteractiveAuthenticationMethod(profile.User);
            interactive.AuthenticationPrompt += (_, e) =>
            {
                foreach (var prompt in e.Prompts)
                {
                    prompt.Response = secret ?? "";
                }
            };
            methods = [new PasswordAuthenticationMethod(profile.User, secret ?? ""), interactive];
        }

        return new ConnectionInfo(profile.Host.Trim(), profile.EffectivePort, profile.User.Trim(), methods)
        {
            Timeout = ConnectTimeout,
        };
    }

    private static string Describe(Exception ex) => ex switch
    {
        SshAuthenticationException => L.T("sftp.loginRejected.key", "the server did not accept the password or the key"),
        SshPassPhraseNullOrEmptyException => L.T("sftp.keyNeedsPassphrase", "the key is protected with a password — enter it"),
        InvalidOperationException when ex.Message.Contains("passphrase", StringComparison.OrdinalIgnoreCase) => L.T("sftp.badPassphrase", "wrong key password"),
        System.Net.Sockets.SocketException s => L.T("sftp.cannotConnect", "could not connect: {0}", s.Message),
        OperationCanceledException or SshOperationTimeoutException => L.T("sftp.noAnswer", "the server does not answer"),
        _ => ex.Message,
    };
}

internal sealed class SftpRemote : IRemoteFiles, IRemoteBrowser
{
    private readonly SftpClient _client;
    private readonly string _root;
    private readonly HashSet<string> _madeFolders = new(StringComparer.Ordinal);

    public SftpRemote(SftpClient client, string root)
    {
        _client = client;
        _root = root;
    }

    /// <summary>SFTP v3 gives whole seconds.</summary>
    public TimeSpan TimePrecision => TimeSpan.FromSeconds(1);

    private string Full(string path) => SyncPaths.ToRemote(_root, path);

    public string Root => _root.Length == 0 ? "/" : _root;

    public async Task<IReadOnlyList<RemoteEntry>> ListFolderAsync(string absolutePath, CancellationToken cancellation)
    {
        var entries = new List<RemoteEntry>();
        try
        {
            await foreach (var entry in _client.ListDirectoryAsync(absolutePath, cancellation).ConfigureAwait(false))
            {
                if (entry.Name is "." or ".." || entry.Name.EndsWith(SyncPaths.TempSuffix, StringComparison.Ordinal))
                {
                    continue;
                }

                var isDirectory = entry.IsDirectory;
                if (entry.Attributes.IsSymbolicLink)
                {
                    // public_html is often a link: show it as the folder it leads to.
                    try
                    {
                        isDirectory = (await _client.GetAttributesAsync(entry.FullName, cancellation).ConfigureAwait(false)).IsDirectory;
                    }
                    catch (SshException)
                    {
                        continue; // a broken link
                    }
                }

                entries.Add(new RemoteEntry(entry.Name, isDirectory, isDirectory ? 0 : entry.Length));
            }
        }
        catch (SftpPermissionDeniedException ex)
        {
            throw new IOException(L.T("sftp.noRights", "no rights on the server ({0})", ex.Message.Trim()), ex);
        }
        catch (SftpPathNotFoundException ex)
        {
            throw new IOException(L.T("sftp.noFolder", "no such folder: {0}", absolutePath), ex);
        }

        return RemoteBrowsing.Sorted(entries);
    }

    public async Task<Dictionary<string, FileState>> ListAsync(IgnoreRules rules, CancellationToken cancellation)
    {
        var result = new Dictionary<string, FileState>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push("");
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            await foreach (var entry in ReadFolderAsync(Full(folder), cancellation).ConfigureAwait(false))
            {
                if (entry.Name is "." or ".." || entry.Attributes.IsSymbolicLink || entry.Name.EndsWith(SyncPaths.TempSuffix, StringComparison.Ordinal))
                {
                    continue; // links may loop or lead outside the site
                }

                var relative = folder.Length == 0 ? entry.Name : folder + "/" + entry.Name;
                if (entry.IsDirectory)
                {
                    if (!rules.IsIgnored(relative, isDirectory: true))
                    {
                        pending.Push(relative);
                    }
                }
                else if (entry.IsRegularFile && !rules.IsIgnored(relative, isDirectory: false))
                {
                    result[relative] = new FileState(entry.Length, new DateTimeOffset(entry.LastWriteTimeUtc, TimeSpan.Zero));
                }
            }
        }

        return result;
    }

    /// <summary>The library's errors do not always say which folder it was.</summary>
    private async IAsyncEnumerable<ISftpFile> ReadFolderAsync(string folder, [EnumeratorCancellation] CancellationToken cancellation)
    {
        await using var entries = _client.ListDirectoryAsync(folder.Length == 0 ? "/" : folder, cancellation).GetAsyncEnumerator(cancellation);
        while (true)
        {
            try
            {
                if (!await entries.MoveNextAsync().ConfigureAwait(false))
                {
                    yield break;
                }
            }
            catch (SftpPathNotFoundException ex)
            {
                throw new IOException(L.T("sftp.noFolder", "no such folder: {0}", folder), ex);
            }
            catch (SftpPermissionDeniedException ex)
            {
                throw new IOException(L.T("sftp.noRights", "no rights on the server ({0})", folder), ex);
            }

            yield return entries.Current;
        }
    }

    public async Task<FileState?> StatAsync(string path, CancellationToken cancellation)
    {
        try
        {
            var attributes = await _client.GetAttributesAsync(Full(path), cancellation).ConfigureAwait(false);
            return new FileState(attributes.Size, new DateTimeOffset(attributes.LastWriteTimeUtc, TimeSpan.Zero));
        }
        catch (SftpPathNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes "name.ide-sync.tmp" next to the file, gives it the old file's permissions and then renames
    /// it over the file: the site never serves a half-written PHP file.
    /// </summary>
    public async Task<FileState> UploadAsync(string path, Stream content, CancellationToken cancellation)
    {
        var target = Full(path);
        var temp = target + SyncPaths.TempSuffix;
        try
        {
            await EnsureFolderAsync(path, cancellation).ConfigureAwait(false);
            var existing = await StatAttributesAsync(target, cancellation).ConfigureAwait(false);
            await _client.UploadFileAsync(content, temp, cancellation).ConfigureAwait(false);
            try
            {
                if (existing is not null)
                {
                    TryCopyPermissions(existing, temp);
                }

                await Task.Run(() => Replace(temp, target, existing is not null), cancellation).ConfigureAwait(false);
            }
            catch
            {
                try { _client.DeleteFile(temp); } catch (Exception) { }
                throw;
            }
        }
        catch (SftpPermissionDeniedException ex)
        {
            throw new IOException(L.T("sftp.noRights", "no rights on the server ({0})", ex.Message.Trim()), ex);
        }

        return await StatAsync(path, cancellation).ConfigureAwait(false)
               ?? throw new IOException(L.T("sftp.notOnServer", "the file did not appear on the server after uploading"));
    }

    private bool _posixRename = true;
    private bool _plainRenameReplaces = true;

    /// <summary>
    /// OpenSSH's posix-rename replaces the file in one step. Servers without it (SFTPGo, some hosting
    /// panels) often replace on a plain rename too; only if that is refused: delete, then rename
    /// (the file is missing for a moment, but never half-written).
    /// </summary>
    private void Replace(string temp, string target, bool targetExists)
    {
        if (_posixRename)
        {
            try
            {
                _client.RenameFile(temp, target, isPosix: true);
                return;
            }
            catch (Exception ex) when (ex is NotSupportedException or SshException && ex is not SftpPermissionDeniedException)
            {
                _posixRename = false;
            }
        }

        if (targetExists && _plainRenameReplaces)
        {
            try
            {
                _client.RenameFile(temp, target);
                return;
            }
            catch (SshException ex) when (ex is not SftpPermissionDeniedException)
            {
                _plainRenameReplaces = false;
            }
        }

        if (!targetExists)
        {
            _client.RenameFile(temp, target);
            return;
        }

        RemoteReplace.ViaBackupAsync(temp, target,
            (from, to) => { _client.RenameFile(from, to); return Task.CompletedTask; },
            path => { _client.DeleteFile(path); return Task.CompletedTask; }).GetAwaiter().GetResult(); // completes synchronously
    }

    private async Task<Renci.SshNet.Sftp.SftpFileAttributes?> StatAttributesAsync(string full, CancellationToken cancellation)
    {
        try
        {
            return await _client.GetAttributesAsync(full, cancellation).ConfigureAwait(false);
        }
        catch (SftpPathNotFoundException)
        {
            return null;
        }
    }

    /// <summary>wp-config.php may be 0600 or 0640: the new version keeps that, not the server's default.</summary>
    private void TryCopyPermissions(Renci.SshNet.Sftp.SftpFileAttributes existing, string temp)
    {
        try
        {
            // ChangePermissions takes the mode written in octal digits: 0644 → 644.
            static int Digit(bool r, bool w, bool x) => (r ? 4 : 0) + (w ? 2 : 0) + (x ? 1 : 0);
            var mode = (short)(Digit(existing.OwnerCanRead, existing.OwnerCanWrite, existing.OwnerCanExecute) * 100
                               + Digit(existing.GroupCanRead, existing.GroupCanWrite, existing.GroupCanExecute) * 10
                               + Digit(existing.OthersCanRead, existing.OthersCanWrite, existing.OthersCanExecute));
            _client.ChangePermissions(temp, mode);
        }
        catch (Exception)
        {
            // Some servers do not allow it: the default permissions are better than no upload.
        }
    }

    public Task DownloadAsync(string path, Stream destination, CancellationToken cancellation) =>
        _client.DownloadFileAsync(Full(path), destination, cancellation);

    public async Task DeleteAsync(string path, CancellationToken cancellation)
    {
        try
        {
            await _client.DeleteFileAsync(Full(path), cancellation).ConfigureAwait(false);
        }
        catch (SftpPathNotFoundException)
        {
        }
    }

    private async Task EnsureFolderAsync(string path, CancellationToken cancellation)
    {
        var slash = path.LastIndexOf('/');
        if (slash < 0)
        {
            return;
        }

        var parts = path[..slash].Split('/');
        var folder = "";
        foreach (var part in parts)
        {
            folder = folder.Length == 0 ? part : folder + "/" + part;
            if (_madeFolders.Contains(folder))
            {
                continue;
            }

            if (!await _client.ExistsAsync(Full(folder), cancellation).ConfigureAwait(false))
            {
                try
                {
                    await _client.CreateDirectoryAsync(Full(folder), cancellation).ConfigureAwait(false);
                }
                catch (SshException)
                {
                    // Another connection may have made it at the same moment.
                    if (!await _client.ExistsAsync(Full(folder), cancellation).ConfigureAwait(false))
                    {
                        throw;
                    }
                }
            }

            _madeFolders.Add(folder);
        }
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            _client.Disconnect();
        }
        catch (Exception)
        {
            // already gone
        }

        _client.Dispose();
        return ValueTask.CompletedTask;
    }
}
