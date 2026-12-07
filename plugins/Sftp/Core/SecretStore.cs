using System;
using Atoll.Core.Security;

namespace SftpPlugin.Core;

/// <summary>
/// Remembered secrets in the OS store, "only for this session" ones in memory (they win: the user just typed them).
/// </summary>
public sealed class LayeredSecretStore(ISecretStore remembered) : ISecretStore
{
    private readonly MemorySecretStore _session = new();

    public string? Get(string key) => _session.Get(key) ?? Remembered(key);

    /// <summary>
    /// The remembered secret; one kept under the name from before the rename (IdeShell/sync/…)
    /// is moved to the new name on first read, so a saved password survives the update.
    /// </summary>
    private string? Remembered(string key)
    {
        if (remembered.Get(key) is { } secret)
        {
            return secret;
        }

        if (LegacyKey(key) is not { } legacy || remembered.Get(legacy) is not { } old)
        {
            return null;
        }

        remembered.Set(key, old);
        remembered.Delete(legacy);
        return old;
    }

    private static string? LegacyKey(string key) =>
        key.StartsWith(SyncProfile.SecretKeyPrefix, StringComparison.Ordinal)
            ? SyncProfile.LegacySecretKeyPrefix + key[SyncProfile.SecretKeyPrefix.Length..]
            : null;

    /// <summary>Remembered: kept in the OS store.</summary>
    public void Set(string key, string secret) => Set(key, secret, remember: true);

    public void Set(string key, string secret, bool remember)
    {
        if (remember)
        {
            _session.Delete(key);
            remembered.Set(key, secret);
        }
        else
        {
            remembered.Delete(key);
            _session.Set(key, secret);
        }
    }

    public bool IsRemembered(string key) => Remembered(key) is not null;

    public void Delete(string key)
    {
        _session.Delete(key);
        remembered.Delete(key);
        if (LegacyKey(key) is { } legacy)
        {
            remembered.Delete(legacy);
        }
    }
}
