using Atoll.Core.Security;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using FluentFTP;
using FluentFTP.Exceptions;
using Atoll.Core.Files;
using SftpPlugin.Core;
using Atoll.Core.Localization;

namespace SftpPlugin.Transport;

/// <summary>
/// FTPS through FluentFTP; always TLS, plain FTP is not offered (the password would travel in clear text).
/// A certificate the system trusts is accepted; a self-signed one (common on cheap hosting) only if the
/// user trusted its fingerprint.
/// </summary>
public sealed class FtpsConnector : IRemoteConnector
{
    private readonly SyncProfile _profile;
    private readonly KnownHosts _knownHosts;
    private readonly ISecretStore _secrets;

    public FtpsConnector(SyncProfile profile, KnownHosts knownHosts, ISecretStore secrets)
    {
        _profile = profile;
        _knownHosts = knownHosts;
        _secrets = secrets;
    }

    public async Task<IRemoteFiles> ConnectAsync(CancellationToken cancellation)
    {
        var config = new FtpConfig
        {
            EncryptionMode = _profile.Protocol == SyncProtocol.FtpsImplicit ? FtpEncryptionMode.Implicit : FtpEncryptionMode.Explicit,
            DataConnectionType = FtpDataConnectionType.AutoPassive,
            ConnectTimeout = 20_000,
            ReadTimeout = 60_000,
            DataConnectionConnectTimeout = 20_000,
            DataConnectionReadTimeout = 60_000,
            SocketKeepAlive = true,
            RetryAttempts = 1,
        };

        var client = new AsyncFtpClient(_profile.Host.Trim(), new NetworkCredential(_profile.User.Trim(), _secrets.Get(_profile.SecretKey) ?? ""), _profile.EffectivePort, config);

        UntrustedServerException? untrusted = null;
        client.ValidateCertificate += (_, e) =>
        {
            if (e.PolicyErrors == SslPolicyErrors.None)
            {
                e.Accept = true;
                return;
            }

            var certificate = X509CertificateLoader.LoadCertificate(e.Certificate.GetRawCertData());
            var fingerprint = "SHA256:" + Convert.ToHexString(SHA256.HashData(certificate.RawData));
            var trust = _knownHosts.Check(_profile.ServerKey, fingerprint);
            e.Accept = trust == HostTrust.Trusted;
            if (!e.Accept)
            {
                untrusted ??= new UntrustedServerException(_profile.ServerKey, fingerprint, trust,
                    L.T("sftp.cert.details", "certificate: {0}\nissued by: {1}\nvalid: {2:dd.MM.yyyy} — {3:dd.MM.yyyy}\n{4}", certificate.Subject, certificate.Issuer, certificate.NotBefore, certificate.NotAfter, CertificateProblems.Describe(e.PolicyErrors)));
            }
        };

        try
        {
            await client.Connect(cancellation).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The server that refused us may have closed the connection already: a goodbye would wait for its answer
            // for the whole ReadTimeout, and the user would learn about a mistyped password a minute later.
            client.Config.DisconnectWithQuit = false;
            await client.DisposeAsync().ConfigureAwait(false);
            if (untrusted is not null)
            {
                throw untrusted;
            }

            if (ex is FtpAuthenticationException)
            {
                throw new LoginFailedException(L.T("sftp.loginRejected", "the server did not accept the user or password"), ex);
            }

            throw new IOException(ex switch
            {
                FtpAuthenticationException => L.T("sftp.loginRejected", "the server did not accept the user or password"),
                FtpSecurityNotAvailableException => L.T("sftp.noTls", "the server does not support FTPS (TLS) — we will not connect without encryption"),
                System.Net.Sockets.SocketException s => L.T("sftp.cannotConnect", "could not connect: {0}", s.Message),
                TimeoutException or OperationCanceledException => L.T("sftp.noAnswer", "the server does not answer"),
                _ => ex.Message,
            }, ex);
        }

        var root = _profile.RemoteRoot.Trim();
        if (!root.StartsWith('/'))
        {
            root = SyncPaths.ToRemote(await client.GetWorkingDirectory(cancellation).ConfigureAwait(false), root.Trim('/'));
        }

        return new FtpsRemote(client, root.TrimEnd('/'));
    }
}

/// <summary>Why the system did not accept a server certificate, in words a site owner understands.</summary>
internal static class CertificateProblems
{
    public static string Describe(SslPolicyErrors errors)
    {
        var lines = new List<string>();
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            lines.Add(L.T("sftp.cert.none", "the server sent no certificate"));
        }

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            lines.Add(L.T("sftp.cert.nameMismatch", "the name in the certificate does not match the server address"));
        }

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors))
        {
            lines.Add(L.T("sftp.cert.untrusted", "the certificate is not signed by a known authority (self-signed) or has expired"));
        }

        return lines.Count == 0 ? "" : L.T("sftp.cert.why", "why we ask:") + string.Join("; ", lines);
    }
}

internal sealed class FtpsRemote : IRemoteFiles, IRemoteBrowser
{
    private readonly AsyncFtpClient _client;
    private readonly string _root;

    public FtpsRemote(AsyncFtpClient client, string root)
    {
        _client = client;
        _root = root;
    }

    /// <summary>
    /// MLSD gives seconds in UTC. Without it, LIST shows minutes in the server's own time zone —
    /// fine here, since server times are only ever compared with earlier server times.
    /// </summary>
    public TimeSpan TimePrecision => _client.HasFeature(FtpCapability.MLST) ? TimeSpan.FromSeconds(1) : TimeSpan.FromMinutes(1);

    private string Full(string path) => SyncPaths.ToRemote(_root, path);

    public string Root => _root.Length == 0 ? "/" : _root;

    public Task<IReadOnlyList<RemoteEntry>> ListFolderAsync(string absolutePath, CancellationToken cancellation) =>
        Explained(async () =>
        {
            var entries = new List<RemoteEntry>();
            foreach (var entry in await ListingAsync(absolutePath, cancellation).ConfigureAwait(false))
            {
                if (entry.Name is "." or ".." || entry.Name.EndsWith(SyncPaths.TempSuffix, StringComparison.Ordinal))
                {
                    continue;
                }

                var isDirectory = entry.Type == FtpObjectType.Directory
                                  || entry.Type == FtpObjectType.Link && entry.LinkObject?.Type == FtpObjectType.Directory;
                if (entry.Type == FtpObjectType.Link && entry.LinkObject is null)
                {
                    isDirectory = await _client.DirectoryExists(SyncPaths.ToRemote(absolutePath, entry.Name), cancellation).ConfigureAwait(false);
                }

                if (isDirectory || entry.Type == FtpObjectType.File)
                {
                    entries.Add(new RemoteEntry(entry.Name, isDirectory, isDirectory ? 0 : entry.Size));
                }
            }

            return RemoteBrowsing.Sorted(entries);
        });

    public Task<Dictionary<string, FileState>> ListAsync(IgnoreRules rules, CancellationToken cancellation) =>
        Explained(() => ListCoreAsync(rules, cancellation));

    public Task<FileState?> StatAsync(string path, CancellationToken cancellation) =>
        Explained(() => StatCoreAsync(path, cancellation));

    public Task<FileState> UploadAsync(string path, Stream content, CancellationToken cancellation) =>
        Explained(() => UploadCoreAsync(path, content, cancellation));

    public Task DownloadAsync(string path, Stream destination, CancellationToken cancellation) =>
        Explained(async () => { await DownloadCoreAsync(path, destination, cancellation).ConfigureAwait(false); return true; });

    public Task DeleteAsync(string path, CancellationToken cancellation) =>
        Explained(async () => { await DeleteCoreAsync(path, cancellation).ConfigureAwait(false); return true; });

    /// <summary>FluentFTP wraps the server's answer ("553 Permission denied") in "see InnerException": show the answer.</summary>
    private static async Task<T> Explained<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (FtpException ex)
        {
            Exception reason = ex;
            while (reason.InnerException is { } next)
            {
                reason = next;
            }

            throw new IOException(reason is FtpCommandException { CompletionCode: "550" or "553" } || reason.Message.Contains("denied", StringComparison.OrdinalIgnoreCase)
                ? L.T("sftp.noRights", "no rights on the server ({0})", reason.Message.Trim())
                : reason.Message.Trim(), ex);
        }
    }

    /// <summary>
    /// The folder's entries, or an error if it could not be read. FluentFTP turns a refusal ("550 Permission denied",
    /// "550 No such file") into an empty list, and some servers do the same themselves; taken for an empty folder,
    /// it would look as if everything in it had been deleted on the server.
    /// </summary>
    private async Task<FtpListItem[]> ListingAsync(string folder, CancellationToken cancellation)
    {
        var path = folder.Length == 0 ? "/" : folder;
        FtpReply reply = default;
        var entries = await WhenPortIsFreeAsync(async () =>
        {
            var found = await _client.GetListing(path, cancellation).ConfigureAwait(false);
            reply = _client.LastReply;
            return found.Length == 0 && reply.Code == PortBusy ? throw new FtpCommandException(reply) : found;
        }, cancellation).ConfigureAwait(false);
        if (entries.Length > 0)
        {
            return entries;
        }

        if (path != "/" && !await _client.DirectoryExists(path, cancellation).ConfigureAwait(false))
        {
            throw new IOException(L.T("sftp.noFolder", "no such folder: {0}", path));
        }

        // A few servers refuse to list an empty folder: "550 No files found".
        if (!reply.Success && !(reply.Message ?? "").Contains("no files", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(L.T("sftp.noRights", "no rights on the server ({0})", $"{path}: {reply.Code} {reply.Message?.Trim()}"));
        }

        return entries;
    }

    private const string PortBusy = "425";

    /// <summary>
    /// Every file and listing takes a new port of the server. A hosting that opens only a hundred of them runs out during
    /// a long sync and answers 425 until the system frees some: nothing has been transferred yet, so wait and ask again.
    /// </summary>
    private static async Task<T> WhenPortIsFreeAsync<T>(Func<Task<T>> open, CancellationToken cancellation)
    {
        for (var wait = 250; ; wait *= 2)
        {
            try
            {
                return await open().ConfigureAwait(false);
            }
            catch (FtpException ex) when (wait <= 8000 && IsPortBusy(ex))
            {
                await Task.Delay(wait, cancellation).ConfigureAwait(false);
            }
        }
    }

    private static bool IsPortBusy(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is FtpCommandException { CompletionCode: PortBusy })
            {
                return true;
            }
        }

        return false;
    }

    private async Task<Dictionary<string, FileState>> ListCoreAsync(IgnoreRules rules, CancellationToken cancellation)
    {
        var result = new Dictionary<string, FileState>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push("");
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            foreach (var entry in await ListingAsync(Full(folder), cancellation).ConfigureAwait(false))
            {
                if (entry.Name is "." or ".." || entry.Name.EndsWith(SyncPaths.TempSuffix, StringComparison.Ordinal))
                {
                    continue;
                }

                var relative = folder.Length == 0 ? entry.Name : folder + "/" + entry.Name;
                if (entry.Type == FtpObjectType.Directory)
                {
                    if (!rules.IsIgnored(relative, isDirectory: true))
                    {
                        pending.Push(relative);
                    }
                }
                else if (entry.Type == FtpObjectType.File && !rules.IsIgnored(relative, isDirectory: false))
                {
                    result[relative] = new FileState(entry.Size, AsUtc(entry.Modified));
                }
            }
        }

        return result;
    }

    private async Task<FileState?> StatCoreAsync(string path, CancellationToken cancellation)
    {
        var info = await _client.GetObjectInfo(Full(path), true, cancellation).ConfigureAwait(false);
        return info is null || info.Type != FtpObjectType.File ? null : new FileState(info.Size, AsUtc(info.Modified));
    }

    /// <summary>
    /// Through a temporary name and a rename, like SFTP: the site never serves a half-written file.
    /// Not through <c>UploadStream</c>: it pauses 100 ms after every file "to let the socket drain"
    /// (FluentFTP 55.1.0) — 300 small files took 10 s instead of 2. The server's "226" after the data
    /// connection closes is what says the file arrived, and the size is checked afterwards.
    /// </summary>
    private async Task<FileState> UploadCoreAsync(string path, Stream content, CancellationToken cancellation)
    {
        var target = Full(path);
        var temp = target + SyncPaths.TempSuffix;
        await EnsureFolderAsync(path, cancellation).ConfigureAwait(false);
        var exists = await _client.FileExists(target, cancellation).ConfigureAwait(false);
        var mode = exists ? await TryGetChmodAsync(target, cancellation).ConfigureAwait(false) : 0;

        long sent;
        var stream = await WhenPortIsFreeAsync(() => _client.OpenWrite(temp, FtpDataType.Binary, -1, cancellation), cancellation).ConfigureAwait(false);
        try
        {
            await content.CopyToAsync(stream, 81920, cancellation).ConfigureAwait(false);
            sent = stream.Position;
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }

        // Closing the data connection does not read the answer (it would be dropped as stale data
        // before the next command, together with a refusal like "552 quota exceeded").
        var reply = await _client.GetReply(cancellation).ConfigureAwait(false);
        if (!reply.Success)
        {
            throw new IOException(reply.Code is "550" or "553" ? L.T("sftp.noRights", "no rights on the server ({0})", reply.Message.Trim()) : L.T("sftp.fileRejected", "the server did not accept the file ({0} {1})", reply.Code, reply.Message.Trim()));
        }

        try
        {
            var written = await _client.GetFileSize(temp, -1, cancellation).ConfigureAwait(false);
            if (written >= 0 && written != sent)
            {
                throw new IOException(L.T("sftp.partialUpload", "the server got {0} bytes out of {1}", written, sent));
            }

            if (mode > 0)
            {
                try { await _client.Chmod(temp, mode, cancellation).ConfigureAwait(false); } catch (FtpException) { }
            }

            try
            {
                // Most servers (vsftpd, ProFTPD, Pure-FTPd, FileZilla Server) replace the target on rename.
                await _client.Rename(temp, target, cancellation).ConfigureAwait(false);
            }
            catch (FtpCommandException) when (exists)
            {
                // Not cancelled halfway: the target is moved aside meanwhile.
                await RemoteReplace.ViaBackupAsync(temp, target,
                    (from, to) => _client.Rename(from, to, CancellationToken.None),
                    path => _client.DeleteFile(path, CancellationToken.None)).ConfigureAwait(false);
            }
        }
        catch
        {
            try { await _client.DeleteFile(temp, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            throw;
        }

        return await StatCoreAsync(path, cancellation).ConfigureAwait(false)
               ?? throw new IOException(L.T("sftp.notOnServer", "the file did not appear on the server after uploading"));
    }

    private readonly HashSet<string> _madeFolders = new(StringComparer.Ordinal);

    /// <summary>Creates the file's folders on the server, asking about each one once per connection.</summary>
    private async Task EnsureFolderAsync(string path, CancellationToken cancellation)
    {
        var slash = path.LastIndexOf('/');
        if (slash < 0)
        {
            return;
        }

        var folder = "";
        foreach (var part in path[..slash].Split('/'))
        {
            folder = folder.Length == 0 ? part : folder + "/" + part;
            if (_madeFolders.Contains(folder))
            {
                continue;
            }

            if (!await _client.DirectoryExists(Full(folder), cancellation).ConfigureAwait(false))
            {
                try
                {
                    await _client.CreateDirectory(Full(folder), false, cancellation).ConfigureAwait(false);
                }
                catch (FtpException)
                {
                    // Another connection may have made it at the same moment.
                    if (!await _client.DirectoryExists(Full(folder), cancellation).ConfigureAwait(false))
                    {
                        throw;
                    }
                }
            }

            _madeFolders.Add(folder);
        }
    }

    /// <summary>Permissions as "644" read as a number; 0 when the server does not tell (SITE CHMOD is optional).</summary>
    private async Task<int> TryGetChmodAsync(string target, CancellationToken cancellation)
    {
        try
        {
            return await _client.GetChmod(target, cancellation).ConfigureAwait(false);
        }
        catch (FtpException)
        {
            return 0;
        }
    }

    private async Task DownloadCoreAsync(string path, Stream destination, CancellationToken cancellation)
    {
        if (!await WhenPortIsFreeAsync(() => _client.DownloadStream(destination, Full(path), 0, null, cancellation), cancellation).ConfigureAwait(false))
        {
            throw new IOException(L.T("sftp.downloadFailed", "could not download the file"));
        }
    }

    private async Task DeleteCoreAsync(string path, CancellationToken cancellation)
    {
        try
        {
            await _client.DeleteFile(Full(path), cancellation).ConfigureAwait(false);
        }
        catch (FtpCommandException)
        {
            if (await _client.FileExists(Full(path), cancellation).ConfigureAwait(false))
            {
                throw;
            }
        }
    }

    /// <summary>The time as the server reports it; marked UTC so that it is stored without local conversion.</summary>
    private static DateTimeOffset AsUtc(DateTime time) =>
        new(DateTime.SpecifyKind(time, DateTimeKind.Utc), TimeSpan.Zero);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _client.Disconnect(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // already gone
        }

        await _client.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>The right connector for a profile.</summary>
public static class RemoteConnectors
{
    public static IRemoteConnector For(SyncProfile profile, KnownHosts knownHosts, ISecretStore secrets) =>
        profile.Protocol == SyncProtocol.Sftp
            ? new SftpConnector(profile, knownHosts, secrets)
            : new FtpsConnector(profile, knownHosts, secrets);
}
