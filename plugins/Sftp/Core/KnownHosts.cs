using System;
using Atoll.Core.Settings;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Atoll.Core.Localization;

namespace SftpPlugin.Core;

public enum HostTrust
{
    Trusted,

    /// <summary>Never connected before: ask once.</summary>
    Unknown,

    /// <summary>The server shows a different key than last time: could be a reinstall, could be an attack.</summary>
    Changed,
}

/// <summary>
/// Servers the user said they trust: SSH host key or TLS certificate fingerprint (SHA-256) per
/// <see cref="SyncProfile.ServerKey"/>. Kept in <c>known-hosts.json</c> of the plugin's data folder.
/// </summary>
public sealed class KnownHosts
{
    private readonly string? _file;
    private readonly SharedJson? _shared;
    private readonly object _lock = new();
    private readonly Dictionary<string, string> _fingerprints;

    /// <param name="file">null: in memory only (tests).</param>
    public KnownHosts(string? file)
    {
        _file = file;
        _fingerprints = file is not null && File.Exists(file)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? new()
            : new();
        _shared = file is null ? null : new SharedJson(file) { Known = JsonSerializer.SerializeToNode(_fingerprints) };
    }

    public HostTrust Check(string server, string fingerprint)
    {
        lock (_lock)
        {
            if (!_fingerprints.TryGetValue(server, out var known))
            {
                return HostTrust.Unknown;
            }

            return string.Equals(known, fingerprint, StringComparison.Ordinal) ? HostTrust.Trusted : HostTrust.Changed;
        }
    }

    public void Trust(string server, string fingerprint)
    {
        lock (_lock)
        {
            _fingerprints[server] = fingerprint;
            if (_file is not null)
            {
                // Into the file as it is now: another window may have trusted another server.
                _shared!.Save(JsonSerializer.SerializeToNode(_fingerprints)!);
            }
        }
    }
}

/// <summary>
/// The server is not trusted yet (or its key changed): nothing was sent, not even the password.
/// The UI shows the fingerprint, and if the user agrees, calls <see cref="KnownHosts.Trust"/> and connects again.
/// </summary>
public sealed class UntrustedServerException(string server, string fingerprint, HostTrust trust, string details)
    : Exception(trust == HostTrust.Changed
        ? L.T("sftp.hostKey.changed", "{0}: the server key has changed since the previous connection — the server may have been replaced", server)
        : L.T("sftp.hostKey.unknown", "{0}: the server has not been checked yet", server))
{
    public string Server { get; } = server;

    /// <summary>"SHA256:…" for SSH, the certificate's SHA-256 for TLS.</summary>
    public string Fingerprint { get; } = fingerprint;

    public HostTrust Trust { get; } = trust;

    /// <summary>Key type and size, or the certificate's subject, issuer and dates.</summary>
    public string Details { get; } = details;
}
