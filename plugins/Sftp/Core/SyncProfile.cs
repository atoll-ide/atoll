using Atoll.Core.Security;
using System;
using Atoll.Core.Settings;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atoll.Core.Localization;

namespace SftpPlugin.Core;

[JsonConverter(typeof(JsonStringEnumConverter<SyncProtocol>))]
public enum SyncProtocol
{
    /// <summary>Files over SSH. Port 22.</summary>
    Sftp,

    /// <summary>FTP that switches to TLS after connecting (AUTH TLS). Port 21.</summary>
    Ftps,

    /// <summary>FTP inside TLS from the first byte. Port 990.</summary>
    FtpsImplicit,
}

[JsonConverter(typeof(JsonStringEnumConverter<SyncAuth>))]
public enum SyncAuth
{
    Password,

    /// <summary>SFTP only: a key file (OpenSSH, PuTTY .ppk, PEM); its passphrase, if any, is kept like a password.</summary>
    PrivateKey,

    /// <summary>SFTP only: keys held by ssh-agent (Windows OpenSSH); the agent signs, no secret is stored here.</summary>
    Agent,
}

/// <summary>
/// One server a project syncs with. Secrets are never here: the password or key passphrase lives
/// in the Windows credential store under <see cref="SecretKey"/>.
/// </summary>
public sealed class SyncProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "";

    public SyncProtocol Protocol { get; set; } = SyncProtocol.Sftp;

    public string Host { get; set; } = "";

    /// <summary>0: the protocol's usual port.</summary>
    public int Port { get; set; }

    public string User { get; set; } = "";

    public SyncAuth Auth { get; set; } = SyncAuth.Password;

    public string KeyFile { get; set; } = "";

    /// <summary>Folder on the server; relative to the login folder unless it starts with "/".</summary>
    public string RemoteRoot { get; set; } = "";

    /// <summary>The local folder that matches <see cref="RemoteRoot"/> (absolute).</summary>
    public string LocalRoot { get; set; } = "";

    /// <summary>Rules in the style of .gitignore.</summary>
    public List<string> Excludes { get; set; } = SyncDefaults.Common.ToList();

    /// <summary>Connections at once.</summary>
    public int Parallel { get; set; } = 4;

    /// <summary>Send a file to the server right after it is saved in the editor (if the server's copy did not change).</summary>
    public bool UploadOnSave { get; set; }

    [JsonIgnore]
    public int EffectivePort => Port > 0 ? Port : Protocol switch
    {
        SyncProtocol.Sftp => 22,
        SyncProtocol.FtpsImplicit => 990,
        _ => 21,
    };

    /// <summary>Name in the Windows credential store.</summary>
    [JsonIgnore]
    public string SecretKey => SecretKeyPrefix + Id;

    /// <summary>Prefix of <see cref="SecretKey"/>.</summary>
    public const string SecretKeyPrefix = "Atoll/sync/";

    /// <summary>The prefix before the IDE was named Atoll; such passwords move on first read (<see cref="LayeredSecretStore"/>).</summary>
    public const string LegacySecretKeyPrefix = "IdeShell/sync/";

    /// <summary>"sftp://user@host:22" — how the server is named in the trusted keys and in messages.</summary>
    [JsonIgnore]
    public string ServerKey => $"{(Protocol == SyncProtocol.Sftp ? "sftp" : "ftps")}://{Host.ToLowerInvariant()}:{EffectivePort}";

    /// <summary>Which two folders the profile joins: when this changes, the base of the last sync says nothing any more.</summary>
    [JsonIgnore]
    public string Places => $"{ServerKey}|{User}|{RemoteRoot.TrimEnd('/')}|{Path.TrimEndingDirectorySeparator(LocalRoot).ToLowerInvariant()}";

    /// <summary>What is wrong with the profile, in the user's language; null if it can be used.</summary>
    public string? Problem()
    {
        if (Host.Trim().Length == 0)
        {
            return L.T("sftp.profile.noHost", "no server is set");
        }

        if (User.Trim().Length == 0)
        {
            return L.T("sftp.profile.noUser", "no user is set");
        }

        if (Port is < 0 or > 65535)
        {
            return L.T("sftp.profile.badPort", "the port must be from 1 to 65535");
        }

        if (Auth is SyncAuth.PrivateKey or SyncAuth.Agent && Protocol != SyncProtocol.Sftp)
        {
            return L.T("sftp.profile.keyOnlySftp", "key sign-in is SFTP only");
        }

        if (Auth == SyncAuth.PrivateKey && !File.Exists(KeyFile))
        {
            return L.T("sftp.profile.noKeyFile", "the key file was not found");
        }

        if (LocalRoot.Length == 0 || !Path.IsPathFullyQualified(LocalRoot))
        {
            return L.T("sftp.profile.noLocalFolder", "no local folder is set");
        }

        return null;
    }
}

/// <summary>All profiles, in <c>profiles.json</c> in the plugin's data folder (not in the project: nothing about the server ends up in git or on the server).</summary>
public sealed class SyncProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _folder;

    private readonly SharedJson _shared;

    public SyncProfileStore(string folder)
    {
        _folder = folder;
        _shared = new SharedJson(File);
    }

    public List<SyncProfile> Profiles { get; private set; } = new();

    private string File => Path.Combine(_folder, "profiles.json");

    /// <summary>Base of the last sync of a profile.</summary>
    public string BaseFileOf(SyncProfile profile) => Path.Combine(_folder, "state", profile.Id + ".json");

    public IEnumerable<SyncProfile> ForFolder(string folder) =>
        Profiles.Where(p => IsInside(p.LocalRoot, folder));

    public void Load()
    {
        Profiles = System.IO.File.Exists(File)
            ? JsonSerializer.Deserialize<List<SyncProfile>>(System.IO.File.ReadAllText(File), JsonOptions) ?? new()
            : new();
        _shared.Known = JsonSerializer.SerializeToNode(Profiles, JsonOptions);
    }

    public void Save()
    {
        // Profiles another window has added or changed stay (Known: what this window has read or written).
        _shared.Save(JsonSerializer.SerializeToNode(Profiles, JsonOptions)!);
    }

    /// <summary>
    /// Forgets what was synced. Needed when the profile starts to point elsewhere: against another folder the old
    /// base would call every file it does not find there deleted, and offer to delete it on the other side too.
    /// </summary>
    public void ForgetBase(SyncProfile profile)
    {
        try { System.IO.File.Delete(BaseFileOf(profile)); } catch (DirectoryNotFoundException) { }
    }

    /// <summary>Forgets the profile and its base (the secret is removed by the caller).</summary>
    public void Remove(SyncProfile profile)
    {
        Profiles.RemoveAll(p => p.Id == profile.Id);
        Save();
        try { System.IO.File.Delete(BaseFileOf(profile)); } catch (IOException) { }
    }

    /// <summary>The profile's folder is the open folder or inside it.</summary>
    public static bool IsInside(string path, string folder)
    {
        var a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return a.Equals(b, StringComparison.OrdinalIgnoreCase)
               || a.StartsWith(b + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
