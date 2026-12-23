using System.Net;
using System.Text;
using Atoll.Core.Security;
using XrayPlugin.Core;

namespace XrayPlugin.Tests;

public sealed class SubscriptionTests
{
    private const string Links = "vless://99c80931-f3f1-4f84-bffd-6eed6030f53d@a.example:443?security=tls#A\r\nhysteria2://x@b.example:1#B\ntrojan://p@c.example:443#C\n";

    private static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Reads_plain_links_base64_and_configs()
    {
        foreach (var body in new[] { Links, Base64(Links), Base64(Links).TrimEnd('=').Insert(40, "\r\n") })
        {
            var content = SubscriptionReader.Parse(body);
            Assert.Equal(["A", "C"], content.Servers.Select(s => s.Name));
            Assert.Equal(1, content.Skipped);
        }

        var json = SubscriptionReader.Parse("""[ { "remarks": "J", "outbounds": [ { "protocol": "vless", "settings": {} } ] }, { "outbounds": [] } ]""");
        Assert.Equal("J", Assert.Single(json.Servers).Name);
        Assert.Equal(1, json.Skipped);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<!DOCTYPE html><a href=\"https://x.example\">sign in</a>")]
    [InlineData("hysteria2://x@b.example:1#B")]
    [InlineData("[]")]
    [InlineData("not a subscription!")]
    public void What_has_no_servers_is_refused(string body) => Assert.Throws<FormatException>(() => SubscriptionReader.Parse(body));

    [Theory]
    [InlineData(" https://p.example/sub/abc?pt=1%3D ", true)]
    [InlineData("vless://a@b:1", false)]
    [InlineData("https://p.example/a\nhttps://p.example/b", false)]
    public void Knows_an_address(string text, bool expected) => Assert.Equal(expected, SubscriptionReader.IsAddress(text));

    [Fact]
    public async Task Fetches_with_the_providers_name_and_never_repeats_the_address_in_errors()
    {
        using var good = new HttpClient(new Answer(HttpStatusCode.OK, Base64(Links), "base64:" + Base64("Мой VPN")));
        var content = await SubscriptionReader.FetchAsync(good, "https://p.example/sub/secret", default);
        Assert.Equal("Мой VPN", content.Title);
        Assert.Equal(2, content.Servers.Count);

        using var bad = new HttpClient(new Answer(HttpStatusCode.Forbidden, "", null));
        var error = await Assert.ThrowsAsync<FormatException>(() => SubscriptionReader.FetchAsync(bad, "https://p.example/sub/secret", default));
        Assert.Contains("403", error.Message);
        Assert.DoesNotContain("secret", error.Message);
        await Assert.ThrowsAsync<FormatException>(() => SubscriptionReader.FetchAsync(good, "http://p.example/sub/secret", default));
    }

    [Fact]
    public void Refreshing_keeps_the_chosen_server_and_the_users_own_ones()
    {
        var folder = Directory.CreateTempSubdirectory("atoll-xray-").FullName;
        try
        {
            var secrets = new MemorySecretStore();
            var store = new ProfileStore(folder, secrets);
            store.Add([new XrayProfile("own", "own", "{}")]);
            var subscription = new XraySubscription("s", "Provider", "https://p.example/sub/secret");
            store.SetSubscription(subscription, SubscriptionReader.Parse(Links).Servers);
            var chosen = store.SelectedId = store.Profiles.Single(p => p.Name == "C").Id;
            store.Save();
            Assert.DoesNotContain("secret", File.ReadAllText(Path.Combine(folder, "profiles.json")));

            var again = new ProfileStore(folder, secrets);
            again.Load();
            Assert.Equal(subscription, Assert.Single(again.Subscriptions));
            again.SetSubscription(subscription, SubscriptionReader.Parse("trojan://new@c.example:443#C\ntrojan://p@d.example:443#D").Servers);
            Assert.Equal(["own", "C", "D"], again.Profiles.Select(p => p.Name));
            Assert.Equal(chosen, again.Selected!.Id);
            Assert.Contains("\"new\"", again.Selected.Content);

            again.RemoveSubscription("s");
            Assert.Equal("own", Assert.Single(again.Profiles).Name);
            Assert.Empty(again.Subscriptions);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class Answer(HttpStatusCode status, string body, string? title) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
            if (title is not null)
            {
                response.Headers.TryAddWithoutValidation("profile-title", title);
            }

            return Task.FromResult(response);
        }
    }
}
