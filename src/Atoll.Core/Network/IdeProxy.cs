using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;

namespace Atoll.Core.Network;

/// <summary>
/// The HTTP proxy of the IDE: its own downloads (<see cref="CreateHandler"/>) and, through environment
/// variables, every process started from then on (terminals, git over https, npm, agents). The system's and the
/// user's settings are never changed. A plugin's proxy (<see cref="Use"/>) wins over the user's own
/// (<see cref="SetUser"/>); without either, requests go the way the system is set up.
/// </summary>
public static class IdeProxy
{
    /// <summary>Never through the proxy: this computer and the names local sites use.</summary>
    public const string LocalNames = "localhost,127.0.0.1,::1,.localhost,.local,.test";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, string?> Originals = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<Registration> Registrations = new();

    // Read once, before our variables are in the environment: it would take them for the system's setting
    // and keep a proxy that is long gone.
    private static readonly Lazy<IWebProxy> SystemProxy = new(() => HttpClient.DefaultProxy);
    private static Uri? _user;
    private static volatile Uri? _current;

    /// <summary>The proxy in use, or null: as the system is set up.</summary>
    public static Uri? Current => _current;

    /// <summary><see cref="Current"/> changed: processes started before have the old one. On the thread that changed it.</summary>
    public static event Action? Changed;

    /// <summary>A handler whose requests follow <see cref="Current"/>, also when it changes later.</summary>
    [PluginApi]
    public static SocketsHttpHandler CreateHandler() => new() { Proxy = new Switch(), UseProxy = true };

    /// <summary>The proxy from the settings; null or not an address <see cref="TryParse"/> takes: none.</summary>
    public static void SetUser(string? address)
    {
        lock (Gate)
        {
            _user = TryParse(address, out var uri) ? uri : null;
        }

        Apply();
    }

    /// <summary>Sends everything through <paramref name="address"/> until the result is disposed; the latest call wins.</summary>
    public static IDisposable Use(Uri address)
    {
        if (!TryParse(address.OriginalString, out var uri))
        {
            throw new ArgumentException("Not an http proxy address", nameof(address));
        }

        var registration = new Registration(uri!);
        lock (Gate)
        {
            Registrations.Add(registration);
        }

        Apply();

        return registration;
    }

    /// <summary>
    /// "http://host:port" or "host:port". Only http proxies: git, npm and Node.js do not all understand SOCKS.
    /// A name and password in the address are refused, as the settings file is plain text.
    /// </summary>
    public static bool TryParse(string? text, out Uri? address)
    {
        address = null;
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "http://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != "http" || uri.Host.Length == 0
            || uri.UserInfo.Length > 0 || uri.PathAndQuery != "/" || uri.Fragment.Length > 0)
        {
            return false;
        }

        address = new Uri($"http://{uri.Authority}");
        return true;
    }

    /// <summary>The variables for a proxy; <paramref name="noProxy"/> is what the user already excludes.</summary>
    public static Dictionary<string, string> Variables(Uri proxy, string? noProxy)
    {
        var address = $"http://{proxy.Host}:{proxy.Port}";
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["HTTP_PROXY"] = address,
            ["HTTPS_PROXY"] = address,
            ["NO_PROXY"] = string.IsNullOrWhiteSpace(noProxy) ? LocalNames : noProxy.TrimEnd(',', ' ') + "," + LocalNames,
            ["NODE_USE_ENV_PROXY"] = "1", // fetch and http of Node.js look at the variables only with this
        };
    }

    /// <summary>The variables <see cref="Variables"/> sets, for a process that must not inherit them (the proxy itself).</summary>
    [PluginApi]
    public static IReadOnlyList<string> VariableNames { get; } = ["HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "NODE_USE_ENV_PROXY"];

    private static void Apply()
    {
        lock (Gate)
        {
            if (!ApplyLocked())
            {
                return;
            }
        }

        Changed?.Invoke();
    }

    private static bool ApplyLocked()
    {
        var next = Registrations.Count > 0 ? Registrations[^1].Address : _user;
        if (next == _current)
        {
            return false;
        }

        if (next is not null)
        {
            _ = SystemProxy.Value;
            foreach (var name in VariableNames.Where(n => !Originals.ContainsKey(n)))
            {
                Originals[name] = Environment.GetEnvironmentVariable(name);
            }

            foreach (var (name, value) in Variables(next, Originals["NO_PROXY"]))
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
        else
        {
            foreach (var (name, value) in Originals)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        _current = next;
        return true;
    }

    private static bool IsLocal(Uri destination) =>
        destination.IsLoopback || LocalNames.Split(',').Any(n => n.StartsWith('.') && destination.Host.EndsWith(n, StringComparison.OrdinalIgnoreCase));

    private sealed class Registration(Uri address) : IDisposable
    {
        public Uri Address { get; } = address;

        public void Dispose()
        {
            lock (Gate)
            {
                if (!Registrations.Remove(this))
                {
                    return;
                }
            }

            Apply();
        }
    }

    /// <summary>Asked for every request, so one client works before, during and after a proxy.</summary>
    private sealed class Switch : IWebProxy
    {
        public ICredentials? Credentials
        {
            get => _current is null ? SystemProxy.Value.Credentials : null;
            set { }
        }

        public Uri? GetProxy(Uri destination) => _current is { } proxy
            ? IsLocal(destination) ? null : proxy
            : SystemProxy.Value.GetProxy(destination);

        public bool IsBypassed(Uri host) => _current is null ? SystemProxy.Value.IsBypassed(host) : IsLocal(host);
    }
}
