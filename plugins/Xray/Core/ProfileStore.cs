using System;
using Atoll.Core.Settings;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atoll.Core.Security;

namespace XrayPlugin.Core;

/// <summary>
/// A server to connect through. <see cref="Content"/> is a client config (outbounds and what goes with them) and is
/// secret. <see cref="SubscriptionId"/>: it came from a subscription and is replaced when that is refreshed.
/// </summary>
public sealed record XrayProfile(string Id, string Name, string Content, string? SubscriptionId = null);

/// <summary>
/// Profiles, subscriptions and choices in profiles.json. A profile's content and a subscription's address are encrypted (AES-256-GCM) with a key kept in the OS
/// credential store: the store itself takes at most 2560 bytes, less than a post-quantum link needs.
/// Only names are readable in the file.
/// </summary>
public sealed class ProfileStore(string folder, ISecretStore secrets)
{
    public const string KeyName = "Atoll/xray/key";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly List<XrayProfile> _profiles = new();
    private readonly List<XraySubscription> _subscriptions = new();
    private List<Entry> _unreadable = new();
    private List<Entry> _unreadableSubscriptions = new();

    public IReadOnlyList<XrayProfile> Profiles => _profiles;

    public IReadOnlyList<XraySubscription> Subscriptions => _subscriptions;

    /// <summary>Names of profiles that cannot be decrypted (the key is gone): they have to be added again.</summary>
    public IReadOnlyList<string> Unreadable => _unreadable.Concat(_unreadableSubscriptions).Select(e => e.Name).ToList();

    public string? SelectedId { get; set; }

    public bool ConnectOnStart { get; set; }

    /// <summary>Kept between connections, so programs started earlier find the proxy again; 0: not chosen yet.</summary>
    public int Port { get; set; }

    public XrayProfile? Selected => _profiles.FirstOrDefault(p => p.Id == SelectedId) ?? _profiles.FirstOrDefault();

    private string FilePath => Path.Combine(folder, "profiles.json");

    private readonly SharedJson _shared = new(Path.Combine(folder, "profiles.json"));

    public void Load()
    {
        _profiles.Clear();
        _subscriptions.Clear();
        _unreadable = new();
        _unreadableSubscriptions = new();
        if (!File.Exists(FilePath))
        {
            return;
        }

        var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath), Json) ?? new Data();
        _shared.Known = JsonSerializer.SerializeToNode(data, Json);
        (SelectedId, ConnectOnStart, Port) = (data.Selected, data.ConnectOnStart, data.Port is > 1023 and <= 65535 ? data.Port : 0);
        var key = data.Profiles.Count + data.Subscriptions.Count > 0 ? Key(create: false) : null;
        foreach (var entry in data.Profiles)
        {
            if (key is not null && Open(entry, key) is { } content)
            {
                _profiles.Add(new XrayProfile(entry.Id, entry.Name, content, entry.Subscription));
            }
            else
            {
                _unreadable.Add(entry);
            }
        }

        foreach (var entry in data.Subscriptions)
        {
            if (key is not null && Open(entry, key) is { } url)
            {
                _subscriptions.Add(new XraySubscription(entry.Id, entry.Name, url));
            }
            else
            {
                _unreadableSubscriptions.Add(entry);
            }
        }
    }

    public void Save()
    {
        var key = _profiles.Count + _subscriptions.Count > 0 ? Key(create: true) : null;
        var data = new Data
        {
            Selected = SelectedId, ConnectOnStart = ConnectOnStart, Port = Port,
            Profiles = _profiles.Select(p => new Entry { Id = p.Id, Name = p.Name, Subscription = p.SubscriptionId, Sealed = Seal(p.Id, p.Content, key!) }).Concat(_unreadable).ToList(),
            Subscriptions = _subscriptions.Select(s => new Entry { Id = s.Id, Name = s.Name, Sealed = Seal(s.Id, s.Url, key!) }).Concat(_unreadableSubscriptions).ToList(),
        };
        // Servers another window has added stay.
        _shared.Save(JsonSerializer.SerializeToNode(data, Json)!);
    }

    public void Add(IEnumerable<XrayProfile> profiles) => _profiles.AddRange(profiles);

    /// <summary>Adds a subscription, or puts its new servers (and name) in place of the old ones.</summary>
    public void SetSubscription(XraySubscription subscription, IEnumerable<XrayProfile> servers)
    {
        var merged = SubscriptionReader.Merge(_profiles.Where(p => p.SubscriptionId == subscription.Id), servers, subscription.Id);
        _profiles.RemoveAll(p => p.SubscriptionId == subscription.Id);
        _profiles.AddRange(merged);
        var index = _subscriptions.FindIndex(s => s.Id == subscription.Id);
        if (index >= 0)
        {
            _subscriptions[index] = subscription;
        }
        else
        {
            _subscriptions.Add(subscription);
        }
    }

    public void RemoveSubscription(string id)
    {
        _subscriptions.RemoveAll(s => s.Id == id);
        _profiles.RemoveAll(p => p.SubscriptionId == id);
    }

    public void Rename(string id, string name)
    {
        var index = _profiles.FindIndex(p => p.Id == id);
        if (index >= 0)
        {
            _profiles[index] = _profiles[index] with { Name = name };
        }
    }

    public void Remove(string id) => _profiles.RemoveAll(p => p.Id == id);

    public void ForgetUnreadable()
    {
        _unreadable.Clear();
        _unreadableSubscriptions.Clear();
    }

    private byte[]? Key(bool create)
    {
        if (secrets.Get(KeyName) is { } saved)
        {
            try
            {
                if (Convert.FromBase64String(saved) is { Length: 32 } key)
                {
                    return key;
                }
            }
            catch (FormatException)
            {
                // Not ours any more: the same as no key.
            }
        }

        if (!create)
        {
            return null;
        }

        var made = RandomNumberGenerator.GetBytes(32);
        secrets.Set(KeyName, Convert.ToBase64String(made));
        return made;
    }

    private static string Seal(string id, string content, byte[] key)
    {
        var plain = Encoding.UTF8.GetBytes(content);
        var result = new byte[12 + 16 + plain.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(result.AsSpan(0, 12), plain, result.AsSpan(28), result.AsSpan(12, 16), Encoding.UTF8.GetBytes(id));
        return Convert.ToBase64String(result);
    }

    private static string? Open(Entry entry, byte[] key)
    {
        try
        {
            var data = Convert.FromBase64String(entry.Sealed);
            if (data.Length < 28)
            {
                return null;
            }

            var plain = new byte[data.Length - 28];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain, Encoding.UTF8.GetBytes(entry.Id));
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }

    private sealed class Data
    {
        public string? Selected { get; set; }
        public bool ConnectOnStart { get; set; }
        public int Port { get; set; }
        public List<Entry> Profiles { get; set; } = new();
        public List<Entry> Subscriptions { get; set; } = new();
    }

    private sealed class Entry
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Subscription { get; set; }
        public string Sealed { get; set; } = "";
    }
}
