using Atoll.Core.Security;
using System.Net;
using System.Net.Sockets;
using Renci.SshNet;
using SftpPlugin.Core;
using SftpPlugin.Transport;

namespace SftpPlugin.Tests;

public sealed class ProfileAndTransportTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ide-sync-profiles-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private SyncProfile Valid(SyncProtocol protocol = SyncProtocol.Sftp) => new()
    {
        Name = "site",
        Protocol = protocol,
        Host = "Example.COM",
        User = "u",
        LocalRoot = Path.GetTempPath(),
    };

    [Fact]
    public void CertificateProblemsAreExplainedInWords()
    {
        var text = CertificateProblems.Describe(
            System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch | System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors);

        Assert.Contains("имя в сертификате не совпадает", text);
        Assert.Contains("самоподписанный", text);
        Assert.DoesNotContain("Remote", text);
        Assert.Equal("", CertificateProblems.Describe(System.Net.Security.SslPolicyErrors.None));
    }

    [Fact]
    public void Ports_and_server_names_by_protocol()
    {
        Assert.Equal(22, Valid().EffectivePort);
        Assert.Equal(21, Valid(SyncProtocol.Ftps).EffectivePort);
        Assert.Equal(990, Valid(SyncProtocol.FtpsImplicit).EffectivePort);
        Assert.Equal("sftp://example.com:22", Valid().ServerKey);
        Assert.Equal("ftps://example.com:2121", new SyncProfile { Protocol = SyncProtocol.Ftps, Host = "example.com", Port = 2121 }.ServerKey);
    }

    [Fact]
    public void Problems_are_explained()
    {
        Assert.Null(Valid().Problem());
        Assert.Equal("не указан сервер", Valid().Let(p => p.Host = " ").Problem());
        Assert.Equal("не указан пользователь", Valid().Let(p => p.User = "").Problem());
        Assert.Equal("вход по ключу есть только у SFTP", Valid(SyncProtocol.Ftps).Let(p => p.Auth = SyncAuth.PrivateKey).Problem());
        Assert.Equal("файл ключа не найден", Valid().Let(p => { p.Auth = SyncAuth.PrivateKey; p.KeyFile = "nope"; }).Problem());
        Assert.Equal("не указана локальная папка", Valid().Let(p => p.LocalRoot = "relative").Problem());
    }

    [Fact]
    public void New_profile_excludes_the_usual_things_and_never_stores_a_secret()
    {
        var store = new SyncProfileStore(_folder);
        var profile = Valid();
        store.Profiles.Add(profile);
        store.Save();

        var json = File.ReadAllText(Path.Combine(_folder, "profiles.json"));
        Assert.DoesNotContain("\"Password\":", json);
        Assert.DoesNotContain("Secret", json);
        Assert.Contains("\"Sftp\"", json); // enums as names: readable and stable

        var loaded = new SyncProfileStore(_folder);
        loaded.Load();
        var again = Assert.Single(loaded.Profiles);
        Assert.Equal(profile.Id, again.Id);
        Assert.Contains("node_modules/", again.Excludes);
        Assert.StartsWith("Atoll/sync/", again.SecretKey);
    }

    [Fact]
    public void Password_saved_before_the_rename_moves_to_the_new_name()
    {
        var os = new MemorySecretStore();
        var profile = Valid();
        var legacy = SyncProfile.LegacySecretKeyPrefix + profile.Id;
        os.Set(legacy, "old-password");
        var secrets = new LayeredSecretStore(os);

        Assert.True(secrets.IsRemembered(profile.SecretKey));
        Assert.Equal("old-password", secrets.Get(profile.SecretKey));
        Assert.Equal("old-password", os.Get(profile.SecretKey));
        Assert.Null(os.Get(legacy));

        os.Set(legacy, "stale");
        secrets.Delete(profile.SecretKey);
        Assert.Null(os.Get(profile.SecretKey));
        Assert.Null(os.Get(legacy));
    }

    [Fact]
    public void Profiles_of_the_open_folder()
    {
        var store = new SyncProfileStore(_folder);
        store.Profiles.Add(Valid().Let(p => p.LocalRoot = @"C:\sites\shop"));
        store.Profiles.Add(Valid().Let(p => p.LocalRoot = @"C:\sites\shop\wp-content\themes\mine"));
        store.Profiles.Add(Valid().Let(p => p.LocalRoot = @"C:\sites\shopping"));

        Assert.Equal(2, store.ForFolder(@"C:\sites\shop").Count());
        Assert.Equal(2, store.ForFolder(@"c:\SITES\shop\").Count());
        Assert.Single(store.ForFolder(@"C:\sites\shopping"));
    }

    [Fact]
    public void Removing_a_profile_removes_its_base()
    {
        var store = new SyncProfileStore(_folder);
        var profile = Valid();
        store.Profiles.Add(profile);
        new SyncBase().Save(store.BaseFileOf(profile));
        Assert.True(File.Exists(store.BaseFileOf(profile)));

        store.Remove(profile);
        Assert.False(File.Exists(store.BaseFileOf(profile)));
        Assert.Empty(store.Profiles);
    }

    [Fact]
    public void Known_hosts_trust_unknown_and_changed()
    {
        var file = Path.Combine(_folder, "known-hosts.json");
        var hosts = new KnownHosts(file);
        Assert.Equal(HostTrust.Unknown, hosts.Check("sftp://a:22", "SHA256:x"));

        hosts.Trust("sftp://a:22", "SHA256:x");
        var reloaded = new KnownHosts(file);
        Assert.Equal(HostTrust.Trusted, reloaded.Check("sftp://a:22", "SHA256:x"));
        Assert.Equal(HostTrust.Changed, reloaded.Check("sftp://a:22", "SHA256:y"));
        Assert.Equal(HostTrust.Unknown, reloaded.Check("sftp://a:2222", "SHA256:x"));

        var changed = new UntrustedServerException("sftp://a:22", "SHA256:y", HostTrust.Changed, "ssh-ed25519");
        Assert.Contains("подмена", changed.Message);
    }

    [Fact]
    public void Password_login_also_answers_keyboard_interactive()
    {
        var info = SftpConnector.ConnectionInfoFor(Valid(), "secret");
        Assert.Collection(info.AuthenticationMethods,
            m => Assert.IsType<PasswordAuthenticationMethod>(m),
            m => Assert.IsType<KeyboardInteractiveAuthenticationMethod>(m));
        Assert.Equal("example.com".Length, info.Host.Length);
    }

    [Theory]
    [InlineData(SyncProtocol.Sftp)]
    [InlineData(SyncProtocol.Ftps)]
    public async Task Nothing_listening_is_a_clear_error_quickly(SyncProtocol protocol)
    {
        // A port that was free a moment ago: connection refused at once.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var profile = Valid(protocol).Let(p => { p.Host = "127.0.0.1"; p.Port = port; });
        var connector = RemoteConnectors.For(profile, new KnownHosts(null), new MemorySecretStore());
        var started = DateTime.UtcNow;
        var error = await Assert.ThrowsAsync<IOException>(() => connector.ConnectAsync(CancellationToken.None));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(15), error.Message);
    }

    [Fact]
    public async Task Server_that_is_not_ssh_is_refused_before_any_password()
    {
        // Talks like an FTP server: the SSH client must give up without sending credentials.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = new MemoryStream();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            await stream.WriteAsync("220 FTP ready\r\n"u8.ToArray());
            var buffer = new byte[4096];
            try
            {
                // Whatever the client says first, then hang up.
                var n = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(30));
                received.Write(buffer, 0, n);
            }
            catch (Exception)
            {
            }
        });

        var secrets = new MemorySecretStore();
        var profile = Valid().Let(p => { p.Host = "127.0.0.1"; p.Port = port; });
        secrets.Set(profile.SecretKey, "top-secret-password");
        await Assert.ThrowsAsync<IOException>(() => RemoteConnectors.For(profile, new KnownHosts(null), secrets).ConnectAsync(CancellationToken.None));
        listener.Stop();
        await server;
        Assert.DoesNotContain("top-secret-password", System.Text.Encoding.UTF8.GetString(received.ToArray()));
    }
}

internal static class ProfileTestExtensions
{
    public static SyncProfile Let(this SyncProfile profile, Action<SyncProfile> change)
    {
        change(profile);
        return profile;
    }
}
