using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;
using Atoll.Core.Network;
using Atoll.Core.Rpc;

namespace XrayPlugin.Core;

/// <summary>
/// A running Xray. The config goes in through its input, so the keys are never in a file or on a command line;
/// it ends together with the IDE, also when the IDE crashes.
/// </summary>
public sealed class XrayProcess : IDisposable
{
    private const int MaxLines = 300;
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(10);

    private readonly Process _process;
    private readonly IReadOnlyList<string> _secrets;
    private readonly Queue<string> _lines = new();
    private bool _stopping;

    private XrayProcess(Process process, IReadOnlyList<string> secrets, int port)
    {
        _process = process;
        _secrets = secrets;
        Address = new Uri($"http://127.0.0.1:{port}");
    }

    public Uri Address { get; }

    /// <summary>It ended without <see cref="Dispose"/>. Comes on a background thread.</summary>
    public event Action? Died;

    /// <summary>What Xray printed last, with the profile's secrets hidden.</summary>
    public string Log
    {
        get
        {
            lock (_lines)
            {
                return string.Join('\n', _lines);
            }
        }
    }

    /// <summary>Starts Xray and waits until its proxy answers on the port.</summary>
    /// <exception cref="InvalidOperationException">It did not start; the message says why.</exception>
    public static async Task<XrayProcess> StartAsync(string executable, string content, int port, CancellationToken cancellationToken)
    {
        var config = XrayConfig.Build(content, port);
        var folder = Path.GetDirectoryName(executable)!;
        var start = new ProcessStartInfo(executable)
        {
            ArgumentList = { "run", "-c", "stdin:" },
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["XRAY_LOCATION_ASSET"] = folder; // geoip.dat and geosite.dat of the same release
        foreach (var name in IdeProxy.VariableNames)
        {
            start.Environment.Remove(name); // it must not go through itself
        }

        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var xray = new XrayProcess(process, XrayConfig.Secrets(content), port);
        process.OutputDataReceived += (_, e) => xray.Add(e.Data);
        process.ErrorDataReceived += (_, e) => xray.Add(e.Data);
        try
        {
            process.Start();
            ChildProcessJob.Add(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                await process.StandardInput.WriteAsync(config.AsMemory(), cancellationToken);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It ended already: its exit is reported below, with what it printed.
            }

            await xray.WaitUntilListeningAsync(port, cancellationToken);
        }
        catch (Exception ex)
        {
            xray.Dispose();
            if (ex is System.ComponentModel.Win32Exception)
            {
                throw new InvalidOperationException(ex.Message, ex);
            }

            throw;
        }

        process.Exited += (_, _) => xray.OnExited();
        if (process.HasExited)
        {
            xray.OnExited();
        }

        return xray;
    }

    /// <summary>The port if it is free, else another free one.</summary>
    public static int FreePort(int preferred)
    {
        foreach (var port in preferred > 0 ? new[] { preferred, 0 } : [0])
        {
            var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            try
            {
                listener.Start();
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            catch (SocketException) when (port != 0)
            {
                // Taken: any other.
            }
            finally
            {
                listener.Stop();
            }
        }

        throw new InvalidOperationException("No free port");
    }

    /// <summary>One request through the proxy to Cloudflare's page that says where the visitor comes from: the time and the country ("DE"; null when not said).</summary>
    /// <exception cref="HttpRequestException">The server does not let it through.</exception>
    public async Task<(TimeSpan Time, string? Country)> CheckAsync(CancellationToken cancellationToken)
    {
        using var http = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy(Address), AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("IDE-proxy-check/1");
        var clock = Stopwatch.StartNew();
        using var response = await http.GetAsync("https://www.cloudflare.com/cdn-cgi/trace", cancellationToken);
        return (clock.Elapsed, Country(await response.Content.ReadAsStringAsync(cancellationToken))); // any answer means it works
    }

    internal static string? Country(string trace) =>
        trace.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("loc=", StringComparison.Ordinal)) is { Length: 6 } line
        && line[4..].All(char.IsAsciiLetterUpper) ? line[4..] : null;

    /// <summary>The last line of Xray's error without the chain of its internal steps.</summary>
    internal static string Reason(string log)
    {
        var line = log.Split('\n').LastOrDefault(l => l.Contains("Failed to start", StringComparison.Ordinal))
                   ?? log.Split('\n').LastOrDefault(l => l.Length > 0) ?? "";
        return line.Split(" > ")[^1].Trim();
    }

    private async Task WaitUntilListeningAsync(int port, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_process.HasExited)
            {
                _process.WaitForExit(); // the rest of its output
                throw new InvalidOperationException(Reason(Log));
            }

            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
                if (!_process.HasExited)
                {
                    return;
                }
            }
            catch (SocketException) when (clock.Elapsed < StartLimit)
            {
                await Task.Delay(30, cancellationToken);
            }
            catch (SocketException)
            {
                throw new InvalidOperationException(L.T("xray.noAnswer", "Xray does not answer"));
            }
        }
    }

    private void Add(string? line)
    {
        if (line is null)
        {
            return;
        }

        foreach (var secret in _secrets)
        {
            line = line.Replace(secret, "•••", StringComparison.Ordinal);
        }

        lock (_lines)
        {
            _lines.Enqueue(line);
            if (_lines.Count > MaxLines)
            {
                _lines.Dequeue();
            }
        }
    }

    private int _reported;

    private void OnExited()
    {
        if (!_stopping && Interlocked.Exchange(ref _reported, 1) == 0)
        {
            Died?.Invoke();
        }
    }

    public bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true; // never started
            }
        }
    }

    public void Dispose()
    {
        if (_stopping)
        {
            return;
        }

        _stopping = true;
        try
        {
            if (!HasExited)
            {
                _process.Kill();
                _process.WaitForExit(2000); // its port and files are free for the next start
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Ended by itself meanwhile.
        }

        _process.Dispose();
    }
}
