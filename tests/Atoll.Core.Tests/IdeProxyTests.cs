using System.Net;
using System.Net.Sockets;
using System.Text;
using Atoll.Core.Network;

namespace Atoll.Core.Tests;

public sealed class IdeProxyTests
{
    [Theory]
    [InlineData("http://127.0.0.1:8080", "http://127.0.0.1:8080/")]
    [InlineData(" proxy.example:3128 ", "http://proxy.example:3128/")]
    public void Reads_an_address(string text, string expected)
    {
        Assert.True(IdeProxy.TryParse(text, out var address));
        Assert.Equal(expected, address!.AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("socks5://127.0.0.1:1080")]
    [InlineData("http://user:secret@host:8080")]
    [InlineData("http://host:8080/path")]
    [InlineData("http://host:port")]
    public void Refuses_what_is_not_an_http_proxy(string? text) => Assert.False(IdeProxy.TryParse(text, out _));

    [Fact]
    public void Keeps_the_users_exclusions()
    {
        var variables = IdeProxy.Variables(new Uri("http://127.0.0.1:8080"), "corp.example");
        Assert.Equal("http://127.0.0.1:8080", variables["HTTPS_PROXY"]);
        Assert.StartsWith("corp.example,localhost,", variables["NO_PROXY"]);
    }

    [Fact]
    public async Task One_client_follows_the_proxy_as_it_comes_and_goes()
    {
        var before = Environment.GetEnvironmentVariable("HTTPS_PROXY");
        using var first = new FakeProxy("first");
        using var second = new FakeProxy("second");
        using var http = new HttpClient(IdeProxy.CreateHandler());

        var one = IdeProxy.Use(first.Address);
        Assert.Equal("first", await http.GetStringAsync("http://site.invalid/"));
        Assert.Equal(first.Address.AbsoluteUri.TrimEnd('/'), Environment.GetEnvironmentVariable("HTTPS_PROXY"));

        var two = IdeProxy.Use(second.Address);
        one.Dispose(); // the older one goes: the newer stays
        Assert.Equal("second", await http.GetStringAsync("http://site.invalid/"));

        two.Dispose();
        two.Dispose();
        Assert.Null(IdeProxy.Current);
        Assert.Equal(before, Environment.GetEnvironmentVariable("HTTPS_PROXY"));
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetStringAsync("http://site.invalid/"));
    }

    /// <summary>Answers every request with its name.</summary>
    private sealed class FakeProxy : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public FakeProxy(string name)
        {
            _listener.Start();
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        using var client = await _listener.AcceptTcpClientAsync();
                        var stream = client.GetStream();
                        _ = await stream.ReadAsync(new byte[4096]);
                        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: {name.Length}\r\n\r\n{name}"));
                    }
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException or IOException)
                {
                }
            });
        }

        public Uri Address { get; }

        public void Dispose() => _listener.Stop();
    }
}
