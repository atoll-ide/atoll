using System.Text;
using System.Text.Json.Nodes;
using Atoll.Core.Security;
using XrayPlugin.Core;

namespace XrayPlugin.Tests;

public sealed class ShareLinkTests
{
    internal const string Id = "99c80931-f3f1-4f84-bffd-6eed6030f53d";
    internal const string RealityKey = "SbVKOEMjK0sIlbwg4akyBg5mL5KZwwB-ed4eEE7YnRc";

    private static string At(JsonObject outbound, string path) =>
        path.Split('.').Aggregate((JsonNode?)outbound, (node, name) => int.TryParse(name, out var i) ? node![i] : node![name])!.ToString();

    [Fact]
    public void Vless_with_reality()
    {
        var server = ShareLinks.Parse($"vless://{Id}@example.com:443?security=reality&sni=www.example.org&fp=firefox&pbk={RealityKey}&sid=6ba85179&spx=%2Fa&flow=xtls-rprx-vision&type=tcp#My%20server");
        Assert.Equal("My server", server.Name);
        Assert.Equal("vless", At(server.Outbound, "protocol"));
        Assert.Equal("443", At(server.Outbound, "settings.port"));
        Assert.Equal("none", At(server.Outbound, "settings.encryption"));
        Assert.Equal("xtls-rprx-vision", At(server.Outbound, "settings.flow"));
        Assert.Equal(RealityKey, At(server.Outbound, "streamSettings.realitySettings.password"));
        Assert.Equal("/a", At(server.Outbound, "streamSettings.realitySettings.spiderX"));
        Assert.Equal("firefox", At(server.Outbound, "streamSettings.realitySettings.fingerprint"));
    }

    [Fact]
    public void Vless_over_xhttp_on_ipv6_without_a_name()
    {
        var server = ShareLinks.Parse($"vless://{Id}@[2001:db8::1]:8443?type=xhttp&security=tls&path=%2Fx%3Fa&host=h.example&mode=auto&alpn=h2%2Chttp%2F1.1&extra=%7B%22noSSEHeader%22%3Atrue%7D");
        Assert.Equal("2001:db8::1", At(server.Outbound, "settings.address"));
        Assert.Equal("2001:db8::1:8443", server.Name);
        Assert.Equal("/x?a", At(server.Outbound, "streamSettings.xhttpSettings.path"));
        Assert.Equal("true", At(server.Outbound, "streamSettings.xhttpSettings.extra.noSSEHeader"));
        Assert.Equal("http/1.1", At(server.Outbound, "streamSettings.tlsSettings.alpn.1"));
        Assert.Equal("chrome", At(server.Outbound, "streamSettings.tlsSettings.fingerprint"));
    }

    [Fact]
    public void Vmess_in_the_older_form()
    {
        var json = $$"""{"v":"2","ps":"Узел 100%","add":"example.com","port":"443","id":"{{Id}}","aid":0,"net":"ws","type":"none","host":"h.example","path":"/ws","tls":"tls"}""";
        var server = ShareLinks.Parse("vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)));
        Assert.Equal("Узел 100%", server.Name);
        Assert.Equal("/ws", At(server.Outbound, "streamSettings.wsSettings.path"));
        Assert.Equal("tls", At(server.Outbound, "streamSettings.security"));
        Assert.Equal("auto", At(server.Outbound, "settings.security"));
    }

    [Fact]
    public void Trojan_is_over_tls_by_default()
    {
        var server = ShareLinks.Parse("trojan://p%40ss%2Fword@example.com:443?sni=a.example#t");
        Assert.Equal("p@ss/word", At(server.Outbound, "settings.password"));
        Assert.Equal("a.example", At(server.Outbound, "streamSettings.tlsSettings.serverName"));
    }

    [Theory]
    [InlineData("ss://YWVzLTI1Ni1nY206cEBzczp3b3Jk@example.com:8388#s")] // base64(aes-256-gcm:p@ss:word)
    [InlineData("ss://YWVzLTI1Ni1nY206cEBzczp3b3JkQGV4YW1wbGUuY29tOjgzODg=#s")] // all of it in base64
    [InlineData("ss://aes-256-gcm:p%40ss%3Aword@example.com:8388/#s")]
    public void Shadowsocks_in_its_three_forms(string link)
    {
        var server = ShareLinks.Parse(link);
        Assert.Equal("s", server.Name);
        Assert.Equal("aes-256-gcm", At(server.Outbound, "settings.method"));
        Assert.Equal("p@ss:word", At(server.Outbound, "settings.password"));
        Assert.Equal("example.com", At(server.Outbound, "settings.address"));
        Assert.Equal("8388", At(server.Outbound, "settings.port"));
    }

    [Theory]
    [InlineData("https://example.com/sub")]
    [InlineData("vless://secret-id@example.com")] // no port
    [InlineData("vless://example.com:443")] // no id
    [InlineData("vmess://not-base64!")]
    [InlineData("ss://YWJj@example.com:1")] // no password
    [InlineData("vless://secret-id@example.com:1?type=kcp&seed=x")] // Xray would ignore the seed
    [InlineData("vless://secret-id@example.com:1?type=xhttp&extra=nojson")]
    [InlineData("ss://YWVzLTI1Ni1nY206eA==@example.com:1?plugin=obfs")]
    public void Damaged_or_unsupported_links_are_refused_without_repeating_them(string link)
    {
        var error = Assert.Throws<FormatException>(() => ShareLinks.Parse(link));
        Assert.DoesNotContain("secret-id", error.Message);
    }
}

public sealed class XrayConfigTests
{
    private const string Client = """
        {
          // a comment, as Xray allows
          "log": { "access": "C:/access.log" },
          "api": { "tag": "api", "listen": "0.0.0.0:9000" },
          "inbounds": [ { "tag": "in", "listen": "0.0.0.0", "port": 1080, "protocol": "socks" }, { "protocol": "tun" } ],
          "outbounds": [ { "protocol": "freedom" }, { "tag": "p", "protocol": "trojan", "settings": { "address": "a.example", "port": 443, "password": "very-secret" } } ],
          "routing": { "rules": [ { "inboundTag": [ "in" ], "outboundTag": "p" } ] },
        }
        """;

    [Fact]
    public void Only_our_proxy_listens_and_only_on_this_computer()
    {
        var profile = Assert.Single(XrayConfig.Import(Client, "work"));
        Assert.Equal("work", profile.Name);
        var config = JsonNode.Parse(XrayConfig.Build(profile.Content, 1234))!;

        var inbound = Assert.Single(config["inbounds"]!.AsArray())!;
        Assert.Equal("127.0.0.1", inbound["listen"]!.ToString());
        Assert.Equal("1234", inbound["port"]!.ToString());
        Assert.Equal("http", inbound["protocol"]!.ToString());
        Assert.Equal("in", inbound["tag"]!.ToString()); // the routing rule still works
        Assert.Null(config["api"]);
        Assert.Null(config["atollInbound"]);
        Assert.Equal("none", config["log"]!["access"]!.ToString());
        Assert.Equal(2, config["outbounds"]!.AsArray().Count);
    }

    [Fact]
    public void Secrets_are_known_for_hiding() => Assert.Equal(["very-secret"], XrayConfig.Secrets(Client));

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "inbounds": [], "outbounds": [ { "protocol": "freedom" } ] }""")] // a server's config
    [InlineData("")]
    public void What_cannot_connect_is_refused(string text) => Assert.Throws<FormatException>(() => XrayConfig.Import(text));

    [Fact]
    public void Several_links_give_several_profiles() =>
        Assert.Equal(["a", "b"], XrayConfig.Import("trojan://x@h.example:1#a\r\n\r\ntrojan://y@h.example:2#b\r\n").Select(p => p.Name));

    [Theory]
    [InlineData("fl=1\nip=192.0.2.1\nloc=DE\ntls=x\n", "DE")]
    [InlineData("<html>loc=DE", null)]
    [InlineData("", null)]
    public void Reads_the_country(string trace, string? expected) => Assert.Equal(expected, XrayProcess.Country(trace));

    [Fact]
    public void The_reason_is_the_end_of_xrays_chain() =>
        Assert.Equal("infra/conf: unknown config id: nope",
            XrayProcess.Reason("Xray 26\n2026 [Info] x\nFailed to start: main: failed to load config files: [stdin:] > infra/conf: failed > infra/conf: unknown config id: nope\n"));
}

public sealed class ProfileStoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("atoll-xray-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Profiles_survive_and_the_file_has_no_secrets()
    {
        var secrets = new MemorySecretStore();
        var content = "{\"password\":\"very-secret " + new string('x', 5000) + "\"}";
        var store = new ProfileStore(_folder, secrets) { SelectedId = "2", ConnectOnStart = true, Port = 23456 };
        store.Add([new XrayProfile("1", "one", "{}"), new XrayProfile("2", "two", content)]);
        store.Save();

        Assert.DoesNotContain("very-secret", File.ReadAllText(Path.Combine(_folder, "profiles.json")));
        var again = new ProfileStore(_folder, secrets);
        again.Load();
        Assert.Equal(content, again.Selected!.Content);
        Assert.True(again.ConnectOnStart);
        Assert.Equal(23456, again.Port);
    }

    [Fact]
    public void Without_the_key_profiles_are_named_and_kept_until_the_user_removes_them()
    {
        var store = new ProfileStore(_folder, new MemorySecretStore());
        store.Add([new XrayProfile("1", "one", "{}")]);
        store.Save();

        var other = new ProfileStore(_folder, new MemorySecretStore());
        other.Load();
        Assert.Empty(other.Profiles);
        Assert.Equal(["one"], other.Unreadable);
        other.Save();
        other.Load();
        Assert.Equal(["one"], other.Unreadable);
        other.ForgetUnreadable();
        other.Save();
        other.Load();
        Assert.Empty(other.Unreadable);
    }
}

/// <summary>With a real Xray: set ATOLL_TEST_XRAY to xray.exe (not in CI: it is not downloaded for the tests).</summary>
public sealed class RealXrayFactAttribute : FactAttribute
{
    public static string? Executable => Environment.GetEnvironmentVariable("ATOLL_TEST_XRAY");

    public RealXrayFactAttribute()
    {
        if (string.IsNullOrEmpty(Executable))
        {
            Skip = "ATOLL_TEST_XRAY is not set";
        }
    }
}

[Collection("real xray")]
public sealed class RealXrayTests
{
    private static async Task<string?> StartErrorAsync(string content)
    {
        try
        {
            using var xray = await XrayProcess.StartAsync(RealXrayFactAttribute.Executable!, content, XrayProcess.FreePort(0), default);
            return null;
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
    }

    [RealXrayFact]
    public async Task Xray_takes_the_config_of_every_kind_of_link()
    {
        const string id = ShareLinkTests.Id;
        var old = Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"add":"h.example","port":443,"id":"{{id}}","net":"grpc","path":"svc","type":"multi","tls":"tls"}"""));
        string[] links =
        [
            $"vless://{id}@h.example:443?security=reality&sni=a.example&fp=chrome&pbk={ShareLinkTests.RealityKey}&sid=6ba85179&flow=xtls-rprx-vision",
            $"vless://{id}@h.example:443?type=xhttp&security=tls&path=%2Fx&host=a.example&mode=auto&extra=%7B%22noSSEHeader%22%3Atrue%7D",
            $"vless://{id}@h.example:443?type=ws&security=tls&path=%2Fx&host=a.example&alpn=http%2F1.1",
            $"vless://{id}@h.example:443?type=httpupgrade&path=%2Fx",
            $"vless://{id}@h.example:443?type=kcp&mtu=1300&tti=50",
            $"vless://{id}@h.example:443?type=tcp&headerType=http&host=a.example&path=%2F",
            $"vmess://{id}@h.example:443?security=tls",
            "vmess://" + old,
            "trojan://password@h.example:443?type=grpc&serviceName=s",
            "ss://aes-256-gcm:password@h.example:8388",
        ];
        foreach (var link in links)
        {
            var error = await StartErrorAsync(XrayConfig.Import(link)[0].Content);
            Assert.True(error is null, $"{link}: {error}");
        }
    }

    [RealXrayFact]
    public async Task A_removed_transport_is_an_error_with_a_reason()
    {
        var error = await StartErrorAsync(XrayConfig.Import($"vless://{ShareLinkTests.Id}@h.example:443?type=quic")[0].Content);
        Assert.Contains("QUIC", error);
    }

    [RealXrayFact]
    public async Task Death_is_reported_and_a_stop_is_not()
    {
        var content = XrayConfig.Import("trojan://password@h.example:443")[0].Content;
        var died = 0;
        var xray = await XrayProcess.StartAsync(RealXrayFactAttribute.Executable!, content, XrayProcess.FreePort(0), default);
        xray.Died += () => died++;
        xray.Dispose();
        await Task.Delay(300);
        Assert.Equal(0, died);
        Assert.True(xray.HasExited);
    }
}
