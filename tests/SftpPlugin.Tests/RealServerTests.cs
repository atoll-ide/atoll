using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Atoll.Core.Security;
using Renci.SshNet;
using SftpPlugin.Core;
using SftpPlugin.Transport;

namespace SftpPlugin.Tests;

/// <summary>
/// Runs only where ATOLL_TEST_SFTPGO points to sftpgo.exe (github.com/drakkan/sftpgo, the portable build)
/// or ATOLL_TEST_SERVER to a description of a running server (<see cref="RunningServer"/>), for example OpenSSH and ProFTPD in WSL.
/// </summary>
public sealed class RealServerTheoryAttribute : TheoryAttribute
{
    public static string? Executable => Environment.GetEnvironmentVariable("ATOLL_TEST_SFTPGO");

    public static string? Running => Environment.GetEnvironmentVariable("ATOLL_TEST_SERVER");

    public RealServerTheoryAttribute()
    {
        if (string.IsNullOrEmpty(Executable) && string.IsNullOrEmpty(Running))
        {
            Skip = "neither ATOLL_TEST_SFTPGO nor ATOLL_TEST_SERVER is set";
        }
    }
}

/// <summary>
/// A server for tests only, already running on this computer. <paramref name="Site"/> is its folder as Windows sees it
/// (<c>\\wsl.localhost\…</c>), the roots are the same folder as each protocol names it. Without a password over SFTP
/// (OpenSSH run by an ordinary user cannot check one) <paramref name="SftpByKey"/> is set.
/// </summary>
public sealed record RunningServer(string Host, string Site, string User, string Password, string KeyFile, bool SftpByKey, int SftpPort, string SftpRoot, int FtpPort, string FtpRoot);

/// <summary>A real SFTP and FTPS server on this computer, serving a temporary folder.</summary>
public sealed class RealServer : IAsyncLifetime
{
    public const string User = "tester";
    public const string Password = "correct horse";

    private Process? _process;

    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "ide-sync-real-" + Guid.NewGuid().ToString("N"));
    public RunningServer? Running { get; private set; }
    public string Site => Running?.Site ?? Path.Combine(Folder, "server");
    public string KeyFile => Running?.KeyFile ?? Path.Combine(Folder, "key.pem");
    public int SftpPort { get; private set; }
    public int FtpPort { get; private set; }

    public async Task InitializeAsync()
    {
        if (RealServerTheoryAttribute.Running is { Length: > 0 } description)
        {
            Running = JsonSerializer.Deserialize<RunningServer>(await File.ReadAllTextAsync(description))!;
            (SftpPort, FtpPort) = (Running.SftpPort, Running.FtpPort);
            return;
        }

        if (RealServerTheoryAttribute.Executable is not { Length: > 0 } exe)
        {
            return;
        }

        Directory.CreateDirectory(Site);
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        await File.WriteAllTextAsync(Path.Combine(Folder, "cert.pem"), certificate.ExportCertificatePem());
        await File.WriteAllTextAsync(KeyFile, rsa.ExportRSAPrivateKeyPem()); // the server's certificate key and the user's SSH key

        SftpPort = FreePort();
        FtpPort = FreePort();
        var start = new ProcessStartInfo(exe,
        [
            "portable", "-c", Path.GetDirectoryName(exe)!, "-d", Site, "-u", User, "-p", Password, "-k", SshPublicKey(rsa), "-g", "*",
            "-s", $"{SftpPort}", "--ftpd-port", $"{FtpPort}", "--ftpd-cert", Path.Combine(Folder, "cert.pem"), "--ftpd-key", KeyFile, "-l", "",
        ])
        { WorkingDirectory = Folder, CreateNoWindow = true };
        // Only this computer may connect. Its usual ports for FTP data (50000-50100) may belong to another program here.
        start.Environment["SFTPGO_SFTPD__BINDINGS__0__ADDRESS"] = "127.0.0.1";
        start.Environment["SFTPGO_FTPD__BINDINGS__0__ADDRESS"] = "127.0.0.1";
        start.Environment["SFTPGO_FTPD__PASSIVE_PORT_RANGE__START"] = "42000";
        start.Environment["SFTPGO_FTPD__PASSIVE_PORT_RANGE__END"] = "42999";
        _process = Process.Start(start)!;
        foreach (var port in new[] { SftpPort, FtpPort })
        {
            await WaitForPortAsync(port);
        }
    }

    public async Task DisposeAsync()
    {
        if (_process is { } process)
        {
            process.Kill();
            await process.WaitForExitAsync();
            process.Dispose();
        }

        try { Directory.Delete(Folder, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task WaitForPortAsync(int port)
    {
        for (var i = 0; i < 100; i++)
        {
            Assert.False(_process!.HasExited, "the server did not start");
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(100);
            }
        }

        Assert.Fail($"nothing listens on {port}");
    }

    private static string SshPublicKey(RSA rsa)
    {
        var p = rsa.ExportParameters(false);
        using var data = new MemoryStream();
        void Put(byte[] bytes)
        {
            data.Write([(byte)(bytes.Length >> 24), (byte)(bytes.Length >> 16), (byte)(bytes.Length >> 8), (byte)bytes.Length]);
            data.Write(bytes);
        }

        Put("ssh-rsa"u8.ToArray());
        Put(p.Exponent!);
        Put(p.Modulus![0] >= 0x80 ? [0, .. p.Modulus] : p.Modulus);
        return "ssh-rsa " + Convert.ToBase64String(data.ToArray());
    }
}

/// <summary>The whole way — listing, transfer, replacement, deletion — against a real server, over SFTP and FTPS.</summary>
public sealed class RealServerTests(RealServer server) : IClassFixture<RealServer>, IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "ide-sync-client-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_data, recursive: true); } catch (IOException) { }
    }

    private sealed class Side(string root)
    {
        public string PathOf(string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

        /// <summary>A time a few seconds apart from the last one: the protocols tell whole seconds.</summary>
        public void Write(string relative, string text)
        {
            var path = PathOf(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var old = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.UtcNow.AddMinutes(-10);
            File.WriteAllText(path, text);
            File.SetLastWriteTimeUtc(path, old.AddSeconds(30));
        }

        public string? Read(string relative) => File.Exists(PathOf(relative)) ? File.ReadAllText(PathOf(relative)) : null;

        public string[] Files() => Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => SyncPaths.FromLocal(root, f)).Order(StringComparer.Ordinal).ToArray()
            : [];
    }

    private sealed record Setup(SyncProfile Profile, SyncService Service, Side Mine, Side Theirs, KnownHosts Hosts, MemorySecretStore Secrets);

    /// <summary>A folder of its own on both sides; the server is trusted unless asked otherwise.</summary>
    private async Task<Setup> SetupAsync(SyncProtocol protocol, bool trust = true)
    {
        var name = Guid.NewGuid().ToString("N");
        var local = Path.Combine(_data, "site");
        Directory.CreateDirectory(local);
        Directory.CreateDirectory(Path.Combine(server.Site, name));
        var profile = new SyncProfile
        {
            Name = "real", Protocol = protocol, Host = server.Running?.Host ?? "127.0.0.1", User = server.Running?.User ?? RealServer.User, LocalRoot = local,
            RemoteRoot = (protocol == SyncProtocol.Sftp ? server.Running?.SftpRoot : server.Running?.FtpRoot) + "/" + name,
            Port = protocol == SyncProtocol.Sftp ? server.SftpPort : server.FtpPort,
        };
        var secrets = new MemorySecretStore();
        if (protocol == SyncProtocol.Sftp && server.Running is { SftpByKey: true })
        {
            (profile.Auth, profile.KeyFile) = (SyncAuth.PrivateKey, server.KeyFile);
        }
        else
        {
            secrets.Set(profile.SecretKey, server.Running?.Password ?? RealServer.Password);
        }

        var hosts = new KnownHosts(null);
        var service = new SyncService(new SyncProfileStore(Path.Combine(_data, "plugin")), p => RemoteConnectors.For(p, hosts, secrets));
        if (trust)
        {
            var unknown = await Assert.ThrowsAsync<UntrustedServerException>(() => service.TestAsync(profile, default));
            hosts.Trust(unknown.Server, unknown.Fingerprint);
        }

        return new Setup(profile, service, new Side(local), new Side(Path.Combine(server.Site, name)), hosts, secrets);
    }

    private static async Task<string> PlanAsync(Setup s) => Describe((await s.Service.CompareAsync(s.Profile, SyncDirection.Both, default)).Plan);

    private static string Describe(SyncPlan plan) => string.Join(", ", plan.Actions.Select(a => $"{a.Kind} {a.Path}"));

    private static async Task<SyncResult> SyncAsync(Setup s, bool deletes = false)
    {
        var plan = (await s.Service.CompareAsync(s.Profile, SyncDirection.Both, default)).Plan;
        return await s.Service.RunAsync(s.Profile, plan.Actions, deletes, null, default);
    }

    [RealServerTheory]
    [InlineData(SyncProtocol.Sftp)]
    [InlineData(SyncProtocol.Ftps)]
    public async Task Both_ways_then_edits_then_deletions(SyncProtocol protocol)
    {
        var s = await SetupAsync(protocol);
        s.Mine.Write("index.php", "<?php // mine");
        s.Mine.Write("css/папка/стиль site.css", "body {}");
        s.Mine.Write("empty.txt", "");
        s.Mine.Write("node_modules/x.js", "excluded");
        s.Theirs.Write("robots.txt", "User-agent: *");
        s.Theirs.Write("wp-content/plugins/a/a.php", "<?php // theirs");

        var first = await SyncAsync(s);
        Assert.Empty(first.Failed);
        string[] all = ["css/папка/стиль site.css", "empty.txt", "index.php", "robots.txt", "wp-content/plugins/a/a.php"];
        Assert.Equal(all, s.Theirs.Files()); // nothing temporary is left behind, nothing excluded sent
        Assert.Equal([.. all[..3], "node_modules/x.js", .. all[3..]], s.Mine.Files());
        Assert.Equal("<?php // mine", s.Theirs.Read("index.php"));
        Assert.Equal("<?php // theirs", s.Mine.Read("wp-content/plugins/a/a.php"));
        Assert.Equal("", await PlanAsync(s));

        s.Mine.Write("index.php", "<?php // mine, second");
        s.Theirs.Write("robots.txt", "User-agent: * second");
        Assert.Equal("Upload index.php, Download robots.txt", await PlanAsync(s));
        Assert.Empty((await SyncAsync(s)).Failed);
        Assert.Equal("<?php // mine, second", s.Theirs.Read("index.php"));
        Assert.Equal("User-agent: * second", s.Mine.Read("robots.txt"));
        Assert.Equal("", await PlanAsync(s));

        File.Delete(s.Mine.PathOf("index.php"));
        File.Delete(s.Theirs.PathOf("robots.txt"));
        Assert.Equal("DeleteRemote index.php, DeleteLocal robots.txt", await PlanAsync(s));
        Assert.Equal(2, (await SyncAsync(s)).SkippedDeletes.Count); // not confirmed: both stay
        Assert.NotNull(s.Theirs.Read("index.php"));
        Assert.NotNull(s.Mine.Read("robots.txt"));
        Assert.Empty((await SyncAsync(s, deletes: true)).Failed);
        Assert.Null(s.Theirs.Read("index.php"));
        Assert.Null(s.Mine.Read("robots.txt"));
        Assert.Equal("", await PlanAsync(s));
    }

    [RealServerTheory]
    [InlineData(SyncProtocol.Sftp)]
    [InlineData(SyncProtocol.Ftps)]
    public async Task Conflicts_and_edits_after_the_preview(SyncProtocol protocol)
    {
        var s = await SetupAsync(protocol);
        foreach (var name in new[] { "both.txt", "late.txt", "gone.txt" })
        {
            s.Mine.Write(name, "one");
        }

        Assert.Empty((await SyncAsync(s)).Failed);

        s.Mine.Write("both.txt", "mine!");
        s.Theirs.Write("both.txt", "theirs, longer");
        s.Mine.Write("late.txt", "mine!");
        File.Delete(s.Mine.PathOf("gone.txt"));
        var plan = (await s.Service.CompareAsync(s.Profile, SyncDirection.Both, default)).Plan;
        Assert.Equal("Conflict both.txt, DeleteRemote gone.txt, Upload late.txt", Describe(plan));
        s.Theirs.Write("late.txt", "edited meanwhile");
        s.Theirs.Write("gone.txt", "edited meanwhile");

        var actions = plan.Actions.Select(a => a.Kind == SyncActionKind.Conflict ? a.Resolve(ConflictChoice.KeepRemote) : a).ToList();
        var result = await s.Service.RunAsync(s.Profile, actions, true, null, default);

        Assert.Empty(result.Failed);
        Assert.Equal(["gone.txt", "late.txt"], result.NewConflicts.Select(c => c.Path).Order(StringComparer.Ordinal));
        Assert.Equal("theirs, longer", s.Mine.Read("both.txt"));
        Assert.Equal("edited meanwhile", s.Theirs.Read("late.txt"));
        Assert.Equal("edited meanwhile", s.Theirs.Read("gone.txt"));
    }

    [RealServerTheory]
    [InlineData(SyncProtocol.Sftp)]
    [InlineData(SyncProtocol.Ftps)]
    public async Task Upload_on_save_sends_only_what_is_safe(SyncProtocol protocol)
    {
        var s = await SetupAsync(protocol);
        s.Mine.Write("a.php", "one");
        s.Mine.Write("b.php", "one");
        Assert.Empty((await SyncAsync(s)).Failed);
        s.Mine.Write("a.php", "two");
        s.Mine.Write("b.php", "two");
        s.Mine.Write("new.php", "new");
        s.Theirs.Write("b.php", "changed there");

        var connector = RemoteConnectors.For(s.Profile, s.Hosts, s.Secrets);
        var result = await s.Service.UploadSavedAsync(s.Profile, new[] { "a.php", "b.php", "new.php" }.Select(s.Mine.PathOf), connector, default);

        Assert.Equal(["a.php", "new.php"], result.Uploaded.Order(StringComparer.Ordinal));
        Assert.Equal("b.php", Assert.Single(result.Conflicts).Path);
        Assert.Equal("two", s.Theirs.Read("a.php"));
        Assert.Equal("changed there", s.Theirs.Read("b.php"));
    }

    [RealServerTheory]
    [InlineData(SyncProtocol.Sftp)]
    [InlineData(SyncProtocol.Ftps)]
    public async Task Strange_server_and_wrong_password_are_refused(SyncProtocol protocol)
    {
        var s = await SetupAsync(protocol, trust: false);
        var unknown = await Assert.ThrowsAsync<UntrustedServerException>(() => s.Service.TestAsync(s.Profile, default));
        Assert.Equal(HostTrust.Unknown, unknown.Trust);
        s.Hosts.Trust(unknown.Server, "SHA256:another");
        Assert.Equal(HostTrust.Changed, (await Assert.ThrowsAsync<UntrustedServerException>(() => s.Service.TestAsync(s.Profile, default))).Trust);

        s.Hosts.Trust(unknown.Server, unknown.Fingerprint);
        s.Theirs.Write("a.txt", "1");
        Assert.Equal(1, await s.Service.TestAsync(s.Profile, default));
        s.Profile.Auth = SyncAuth.Password;
        s.Secrets.Set(s.Profile.SecretKey, "wrong");
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAsync<LoginFailedException>(() => s.Service.TestAsync(s.Profile, default));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"a wrong password took {watch.Elapsed.TotalSeconds:0} s to be reported");
    }

    private static SftpClient Ssh(RunningServer running)
    {
        var client = running.SftpByKey
            ? new SftpClient(running.Host, running.SftpPort, running.User, new PrivateKeyFile(running.KeyFile))
            : new SftpClient(running.Host, running.SftpPort, running.User, running.Password);
        client.Connect();
        return client;
    }

    /// <summary>A folder that could not be read is not an empty one: its files here would be offered for deletion.</summary>
    [RealServerTheory]
    [InlineData(SyncProtocol.Sftp)]
    [InlineData(SyncProtocol.Ftps)]
    public async Task A_folder_that_cannot_be_read_is_an_error_not_a_deletion(SyncProtocol protocol)
    {
        var s = await SetupAsync(protocol);
        s.Mine.Write("index.php", "one");
        s.Mine.Write("secret/a.php", "one");
        Assert.Empty((await SyncAsync(s)).Failed);
        Directory.CreateDirectory(s.Theirs.PathOf("empty"));
        Assert.Equal("", await PlanAsync(s)); // an empty folder is fine

        if (server.Running is { } running)
        {
            using var ssh = Ssh(running);
            var secret = running.SftpRoot + "/" + Path.GetFileName(s.Profile.RemoteRoot) + "/secret";
            foreach (short mode in new short[] { 0, 111 })
            {
                ssh.ChangePermissions(secret, mode);
                Assert.Contains("secret", (await Assert.ThrowsAsync<IOException>(() => PlanAsync(s))).Message);
            }

            ssh.ChangePermissions(secret, 755);
            Assert.Equal("", await PlanAsync(s));
        }

        Directory.Move(s.Theirs.PathOf(""), s.Theirs.PathOf("").TrimEnd('\\') + "-moved");
        Assert.Contains(Path.GetFileName(s.Profile.RemoteRoot), (await Assert.ThrowsAsync<IOException>(() => PlanAsync(s))).Message);
    }

    /// <summary>wp-config.php is often 0600 or 0640: a new version must not open it to the neighbours on the hosting.</summary>
    [RealServerTheory]
    [InlineData(SyncProtocol.Sftp)]
    [InlineData(SyncProtocol.Ftps)]
    public async Task A_replaced_file_keeps_its_permissions(SyncProtocol protocol)
    {
        if (server.Running is not { } running)
        {
            return; // a server on Windows has no permissions of this kind
        }

        var s = await SetupAsync(protocol);
        string[] names = ["wp-config.php", "group.php", "run.sh", "usual.php"];
        foreach (var name in names)
        {
            s.Mine.Write(name, "one");
        }

        Assert.Empty((await SyncAsync(s)).Failed);

        using var ssh = Ssh(running);
        var root = running.SftpRoot + "/" + Path.GetFileName(s.Profile.RemoteRoot);
        string Mode(string name)
        {
            var f = ssh.GetAttributes(root + "/" + name);
            static int Digit(bool r, bool w, bool x) => (r ? 4 : 0) + (w ? 2 : 0) + (x ? 1 : 0);
            return $"{Digit(f.OwnerCanRead, f.OwnerCanWrite, f.OwnerCanExecute)}{Digit(f.GroupCanRead, f.GroupCanWrite, f.GroupCanExecute)}{Digit(f.OthersCanRead, f.OthersCanWrite, f.OthersCanExecute)}";
        }

        Assert.Equal("644", Mode("usual.php"));
        ssh.ChangePermissions(root + "/wp-config.php", 600);
        ssh.ChangePermissions(root + "/group.php", 640);
        ssh.ChangePermissions(root + "/run.sh", 755);

        foreach (var name in names)
        {
            s.Mine.Write(name, "two");
        }

        Assert.Empty((await SyncAsync(s)).Failed);
        Assert.Equal("two", s.Theirs.Read("usual.php"));
        Assert.Equal(["600", "640", "755", "644"], names.Select(Mode));
    }

    [RealServerTheory]
    [InlineData(SyncProtocol.Sftp)]
    public async Task Signs_in_with_a_key_file(SyncProtocol protocol)
    {
        var s = await SetupAsync(protocol);
        s.Secrets.Delete(s.Profile.SecretKey);
        s.Profile.Auth = SyncAuth.PrivateKey;
        s.Profile.KeyFile = server.KeyFile;
        Assert.Null(s.Profile.Problem());
        Assert.Equal(0, await s.Service.TestAsync(s.Profile, default));
    }

    [RealServerTheory]
    [InlineData(SyncProtocol.Sftp)]
    [InlineData(SyncProtocol.Ftps)]
    public async Task A_large_site(SyncProtocol protocol)
    {
        var s = await SetupAsync(protocol);
        for (var i = 0; i < 3000; i++)
        {
            s.Theirs.Write($"wp-includes/d{i % 60}/f{i}.php", $"<?php // {i}");
        }

        var watch = Stopwatch.StartNew();
        var preview = await s.Service.CompareAsync(s.Profile, SyncDirection.Both, default);
        var compared = watch.Elapsed;
        Assert.Equal(3000, preview.Plan.Actions.Count);

        watch.Restart();
        var result = await s.Service.RunAsync(s.Profile, preview.Plan.Actions, false, null, default);
        Assert.Empty(result.Failed);
        Assert.Equal(3000, result.Done.Count);
        var downloaded = watch.Elapsed;
        Assert.Equal("", await PlanAsync(s));
        if (Environment.GetEnvironmentVariable("ATOLL_TEST_TIMES") is { Length: > 0 } file)
        {
            await File.AppendAllTextAsync($"{file}.{protocol}", $"{protocol}: 3000 files, compare {compared.TotalSeconds:0.00} s, download {downloaded.TotalSeconds:0.0} s\n");
        }
    }
}
