using System.Diagnostics;
using System.Reflection;
using Atoll.Core.Network;
using Atoll.Core.Security;
using Atoll.Sdk;
using XrayPlugin.Core;

namespace XrayPlugin.Tests;

/// <summary>The whole way with a real Xray (ATOLL_TEST_XRAY): our Xray → an Xray server on this computer → the internet.</summary>
[Collection("real xray")]
public sealed class ConnectionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("atoll-xray-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // The server's config is let go a moment after the server ends.
        }
    }

    [RealXrayFact]
    public async Task Connects_survives_the_death_of_xray_and_goes_back_to_direct()
    {
        var before = Environment.GetEnvironmentVariable("HTTPS_PROXY");
        var serverPort = XrayProcess.FreePort(0);
        var config = Path.Combine(_folder, "server.json");
        File.WriteAllText(config, $$"""
            { "log": { "loglevel": "info" },
              "inbounds": [ { "listen": "127.0.0.1", "port": {{serverPort}}, "protocol": "vless", "settings": { "clients": [ { "id": "{{ShareLinkTests.Id}}" } ], "decryption": "none" } } ],
              "outbounds": [ { "protocol": "freedom" } ] }
            """);
        var seen = new List<string>();
        using var server = Process.Start(new ProcessStartInfo(RealXrayFactAttribute.Executable!)
        {
            ArgumentList = { "run", "-c", config }, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        })!;
        server.OutputDataReceived += (_, e) =>
        {
            lock (seen)
            {
                seen.Add(e.Data ?? "");
            }
        };
        server.BeginOutputReadLine();
        try
        {
            var host = DispatchProxy.Create<IIdeHost, FakeHost>();
            var fake = (FakeHost)(object)host;
            var store = new ProfileStore(_folder, new MemorySecretStore());
            store.Add(XrayConfig.Import($"vless://{ShareLinkTests.Id}@127.0.0.1:{serverPort}#local"));
            using var connection = new Connection(host, store, action => action());

            await connection.ConnectAsync(store.Selected!);
            Assert.True(connection.State == ConnectionState.On && !connection.HasProblem, connection.Details + "\n" + connection.Log);
            var port = store.Port;
            Assert.Equal($"http://127.0.0.1:{port}", Environment.GetEnvironmentVariable("HTTPS_PROXY"));
            using (var http = new HttpClient(IdeProxy.CreateHandler()))
            {
                using var answer = await http.GetAsync("https://example.com/");
                Assert.True(answer.IsSuccessStatusCode);
            }

            lock (seen)
            {
                Assert.Contains(seen, l => l.Contains("cloudflare.com:443"));
                Assert.Contains(seen, l => l.Contains("example.com:443"));
            }

            // Xray dies: nothing goes around the proxy until the user answers the strip.
            var ours = Assert.Single(Process.GetProcessesByName("xray"), p => p.Id != server.Id && p.StartTime > server.StartTime);
            ours.Kill();
            await WaitAsync(() => connection.State == ConnectionState.Lost);
            Assert.NotNull(IdeProxy.Current);
            using (var http = new HttpClient(IdeProxy.CreateHandler()))
            {
                await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("https://example.com/"));
            }

            fake.Banner.SetResult(0); // "Reconnect"
            await WaitAsync(() => connection.State == ConnectionState.On && !connection.HasProblem && connection.Details.Contains("ms"));
            Assert.Equal(port, store.Port); // terminals opened before find it again

            connection.Disconnect();
            Assert.Null(IdeProxy.Current);
            Assert.Equal(before, Environment.GetEnvironmentVariable("HTTPS_PROXY"));
        }
        finally
        {
            server.Kill();
            await server.WaitForExitAsync();
        }
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(100);
        }

        Assert.True(condition());
    }

    public class FakeHost : DispatchProxy
    {
        public TaskCompletionSource<int> Banner { get; } = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(IIdeHost.FindTool) => Path.GetDirectoryName(RealXrayFactAttribute.Executable),
            nameof(IIdeHost.EnsureToolAsync) => Task.FromResult(Path.GetDirectoryName(RealXrayFactAttribute.Executable)),
            nameof(IIdeHost.UseProxy) => IdeProxy.Use((Uri)args![0]!),
            nameof(IIdeHost.ShowBannerAsync) => Banner.Task,
            nameof(IIdeHost.CloseBanner) or nameof(IIdeHost.SetStatus) => null,
            _ => throw new NotSupportedException(method.Name),
        };
    }
}
