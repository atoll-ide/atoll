using System;
using System.Net.Http;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;
using Atoll.Sdk;
using Avalonia.Threading;
using XrayPlugin.Core;

namespace XrayPlugin;

public enum ConnectionState
{
    Off,
    Connecting,
    On,

    /// <summary>Xray ended by itself. The proxy stays set, so nothing goes around it unnoticed until the user decides.</summary>
    Lost,
}

/// <summary>Connects and disconnects: runs Xray and points the IDE at it. All members are used on the UI thread.</summary>
internal sealed class Connection(IIdeHost host, ProfileStore store, Action<Action>? post = null) : IDisposable
{
    private const string ToolId = "xray-core";
    private const string BannerId = "xray-lost";

    private readonly Action<Action> _post = post ?? (action => Dispatcher.UIThread.Post(action));
    private XrayProcess? _process;
    private IDisposable? _proxy;
    private CancellationTokenSource? _work;
    private string _lastLog = "";

    public ConnectionState State { get; private set; }

    /// <summary>The profile connected (or being connected) to.</summary>
    public XrayProfile? Profile { get; private set; }

    /// <summary>A line about the state: an error, the time of the check.</summary>
    public string Details { get; private set; } = "";

    public bool HasProblem { get; private set; }

    public string Log => _process?.Log ?? _lastLog;

    public event Action? Changed;

    /// <param name="atStart">The IDE is starting: Xray is not offered for download, and nothing goes out before the proxy is up.</param>
    public async Task ConnectAsync(XrayProfile profile, bool atStart = false)
    {
        _work?.Cancel();
        var work = _work = new CancellationTokenSource();
        host.CloseBanner(BannerId);
        StopProcess();
        Profile = profile;
        Set(ConnectionState.Connecting, "");
        try
        {
            var port = XrayProcess.FreePort(store.Port);
            if (atStart)
            {
                UseProxy(port);
            }

            var folder = atStart
                ? host.FindTool(ToolId)
                : await host.EnsureToolAsync(ToolId, L.T("xray.needsCore", "Connecting needs the program Xray-core"));
            if (work.IsCancellationRequested)
            {
                return;
            }

            if (folder is null)
            {
                Fail(L.T("xray.noCore", "Xray-core is not installed"));
                return;
            }

            var process = await XrayProcess.StartAsync(Path.Combine(folder, "xray.exe"), profile.Content, port, work.Token);
            if (work.IsCancellationRequested)
            {
                process.Dispose();
                return;
            }

            _process = process;
            process.Died += () => _post(() => OnDied(process));
            if (store.Port == 0) // a port taken now is another window's connection: the usual one stays the choice
            {
                store.Port = port;
                TrySave();
            }

            UseProxy(port);
            Set(ConnectionState.On, L.T("xray.checking", "Checking the connection…"));
            if (process.HasExited)
            {
                OnDied(process);
                return;
            }

            await CheckAsync();
        }
        catch (OperationCanceledException)
        {
            // Disconnected or connecting to another profile.
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or IOException)
        {
            if (!work.IsCancellationRequested)
            {
                Fail(ex.Message);
            }
        }
    }

    public void Disconnect()
    {
        _work?.Cancel();
        host.CloseBanner(BannerId);
        StopProcess();
        RemoveProxy();
        Profile = null;
        Set(ConnectionState.Off, "");
    }

    /// <summary>One request through the proxy; the connection stays whatever comes out.</summary>
    public async Task CheckAsync()
    {
        if (_process is not { } process || _work is not { } work)
        {
            return;
        }

        Set(State, L.T("xray.checking", "Checking the connection…"));
        string details;
        var problem = false;
        try
        {
            var (time, country) = await process.CheckAsync(work.Token);
            details = country is null
                ? L.T("xray.works", "Works, an answer in {0} ms", (int)time.TotalMilliseconds)
                : L.T("xray.worksFrom", "Works, an answer in {0} ms · sites see the country: {1}", (int)time.TotalMilliseconds, country);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            details = L.T("xray.noTraffic", "Xray runs, but the server does not let requests through. Check the link; the log may say more.");
            problem = true;
        }

        if (ReferenceEquals(_process, process) && !work.IsCancellationRequested && State == ConnectionState.On)
        {
            Set(ConnectionState.On, details, problem);
        }
    }

    private void OnDied(XrayProcess process)
    {
        if (!ReferenceEquals(_process, process) || State == ConnectionState.Lost)
        {
            return;
        }

        var reason = XrayProcess.Reason(process.Log);
        StopProcess();
        Set(ConnectionState.Lost, L.T("xray.lost.details", "Xray stopped: {0}", reason), problem: true);
        _ = AskAsync();
    }

    private async Task AskAsync()
    {
        var profile = Profile;
        var answer = await host.ShowBannerAsync(BannerId,
            L.T("xray.lost", "The Xray connection was lost. Until you decide, the IDE and what it started have no network."),
            [L.T("xray.reconnect", "Reconnect"), L.T("xray.direct", "Work without the Proxy")]);
        if (State != ConnectionState.Lost)
        {
            return;
        }

        if (answer == 0 && profile is not null)
        {
            await ConnectAsync(profile);
        }
        else if (answer == 1)
        {
            Disconnect();
        }
    }

    /// <summary>Did not connect. After a proxy that was in use the choice is the user's again; else all is as before.</summary>
    private void Fail(string message)
    {
        StopProcess();
        if (_proxy is not null)
        {
            Set(ConnectionState.Lost, message, problem: true);
            _ = AskAsync();
            return;
        }

        Profile = null;
        Set(ConnectionState.Off, message, problem: true);
    }

    private void UseProxy(int port)
    {
        var previous = _proxy;
        _proxy = host.UseProxy(new Uri($"http://127.0.0.1:{port}"));
        previous?.Dispose();
    }

    private void RemoveProxy()
    {
        _proxy?.Dispose();
        _proxy = null;
    }

    private void StopProcess()
    {
        if (_process is { } process)
        {
            _lastLog = process.Log;
            _process = null;
            process.Dispose();
        }
    }

    private void TrySave()
    {
        try
        {
            store.Save();
        }
        catch (Exception ex)
        {
            host.SetStatus(L.T("xray.notSaved", "Xray: the servers were not saved — {0}", ex.Message));
        }
    }

    private void Set(ConnectionState state, string details, bool problem = false)
    {
        (State, Details, HasProblem) = (state, details, problem);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        Changed = null;
        Disconnect();
    }
}
