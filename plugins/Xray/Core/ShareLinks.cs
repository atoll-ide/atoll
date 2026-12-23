using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Atoll.Core.Localization;

namespace XrayPlugin.Core;

/// <summary>A server from a link: its name and Xray's "outbound" for it.</summary>
public sealed record SharedServer(string Name, JsonObject Outbound);

/// <summary>
/// Share links → Xray outbounds: vless, vmess (the standard form and v2rayN's base64 JSON), trojan, ss.
/// The standard is github.com/XTLS/Xray-core/discussions/716. What a link asks for and Xray no longer has is an
/// error here when Xray itself would ignore it silently; the rest Xray reports when it starts.
/// Errors never contain the link: it is a secret.
/// </summary>
public static class ShareLinks
{
    private static readonly string[] Schemes = ["vless", "vmess", "trojan", "ss"];

    public static bool IsLink(string text) =>
        Schemes.Any(s => text.TrimStart().StartsWith(s + "://", StringComparison.OrdinalIgnoreCase));

    /// <exception cref="FormatException">Not a link this plugin understands; the message is for the user.</exception>
    public static SharedServer Parse(string link)
    {
        link = link.Trim();
        var colon = link.IndexOf("://", StringComparison.Ordinal);
        var scheme = colon > 0 ? link[..colon].ToLowerInvariant() : "";
        var body = colon > 0 ? link[(colon + 3)..] : "";
        return scheme switch
        {
            "vmess" when !body.Contains('@') => ParseVmessJson(body),
            "vless" or "vmess" or "trojan" => ParseStandard(scheme, link),
            "ss" => ParseShadowsocks(body),
            _ => throw new FormatException(L.T("xray.link.unknown", "Not a vless, vmess, trojan or ss link")),
        };
    }

    private static SharedServer ParseStandard(string scheme, string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Host.Length == 0 || uri.Port is <= 0 or > 65535)
        {
            throw Broken();
        }

        var secret = Uri.UnescapeDataString(uri.UserInfo);
        if (secret.Length == 0)
        {
            throw Broken();
        }

        var query = Query(uri.Query);
        var host = uri.Host.Trim('[', ']');
        var settings = new JsonObject { ["address"] = host, ["port"] = uri.Port };
        switch (scheme)
        {
            case "vless":
                settings["id"] = secret;
                settings["encryption"] = Get(query, "encryption") ?? "none";
                if (Get(query, "flow") is { } flow)
                {
                    settings["flow"] = flow;
                }

                break;
            case "vmess":
                settings["id"] = secret;
                settings["security"] = Get(query, "encryption") ?? "auto";
                break;
            default:
                settings["password"] = secret;
                break;
        }

        var stream = Stream(query, scheme == "trojan" ? "tls" : "none");
        return Server(scheme, uri.Fragment.TrimStart('#'), host, uri.Port, settings, stream);
    }

    /// <summary>v2rayN's older form: base64 of a JSON object.</summary>
    private static SharedServer ParseVmessJson(string body)
    {
        JsonObject json;
        try
        {
            json = JsonNode.Parse(Base64(body.Split('#')[0])) as JsonObject ?? throw Broken();
        }
        catch (JsonException)
        {
            throw Broken();
        }

        string? Field(string name) => json[name] is JsonValue v && v.ToString() is { Length: > 0 } text ? text : null;

        if (Field("aid") is { } aid && aid != "0")
        {
            throw new FormatException(L.T("xray.link.alterId", "This VMess link uses alterId, which Xray no longer supports: ask for a new link"));
        }

        if (Field("add") is not { } host || Field("id") is not { } id || !int.TryParse(Field("port"), out var port) || port is <= 0 or > 65535)
        {
            throw Broken();
        }

        var network = Field("net") ?? "tcp";
        var query = new Dictionary<string, string>(StringComparer.Ordinal) { ["type"] = network };
        void Copy(string from, string to)
        {
            if (Field(from) is { } value)
            {
                query[to] = value;
            }
        }

        Copy("tls", "security");
        Copy("sni", "sni");
        Copy("alpn", "alpn");
        Copy("fp", "fp");
        Copy("host", "host");
        if (network == "grpc")
        {
            Copy("path", "serviceName");
            Copy("type", "mode");
        }
        else
        {
            Copy("path", "path");
            Copy("type", network == "xhttp" ? "mode" : "headerType");
        }

        var settings = new JsonObject { ["address"] = host, ["port"] = port, ["id"] = id, ["security"] = Field("scy") ?? "auto" };
        return Server("vmess", Uri.EscapeDataString(Field("ps") ?? ""), host, port, settings, Stream(query, "none"));
    }

    /// <summary>SIP002 (method:password, plain or base64, before "@") and the older form where all of it is base64.</summary>
    private static SharedServer ParseShadowsocks(string body)
    {
        var hash = body.IndexOf('#');
        var name = hash >= 0 ? body[(hash + 1)..] : "";
        body = hash >= 0 ? body[..hash] : body;
        var question = body.IndexOf('?');
        var query = Query(question >= 0 ? body[question..] : "");
        body = (question >= 0 ? body[..question] : body).TrimEnd('/');
        if (Get(query, "plugin") is not null)
        {
            throw new FormatException(L.T("xray.link.ssPlugin", "Shadowsocks links with a plugin are not supported"));
        }

        if (!body.Contains('@'))
        {
            body = Base64(body);
        }

        var at = body.LastIndexOf('@');
        if (at <= 0 || !Uri.TryCreate("ss://" + body[(at + 1)..], UriKind.Absolute, out var server) || server.Port is <= 0 or > 65535)
        {
            throw Broken();
        }

        var user = body[..at];
        user = user.Contains(':') ? Uri.UnescapeDataString(user)
            : user.Contains("%3A", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(user)
            : Base64(Uri.UnescapeDataString(user));
        var colon = user.IndexOf(':');
        if (colon <= 0 || colon == user.Length - 1)
        {
            throw Broken();
        }

        var host = server.Host.Trim('[', ']');
        var settings = new JsonObject
        {
            ["address"] = host, ["port"] = server.Port, ["method"] = user[..colon], ["password"] = user[(colon + 1)..],
        };
        return Server("shadowsocks", name, host, server.Port, settings, null);
    }

    private static SharedServer Server(string protocol, string escapedName, string host, int port, JsonObject settings, JsonObject? stream)
    {
        var name = Uri.UnescapeDataString(escapedName).Trim();
        var outbound = new JsonObject { ["tag"] = "proxy", ["protocol"] = protocol, ["settings"] = settings };
        if (stream is not null)
        {
            outbound["streamSettings"] = stream;
        }

        return new SharedServer(name.Length > 0 ? name : $"{host}:{port}", outbound);
    }

    private static JsonObject Stream(Dictionary<string, string> query, string defaultSecurity)
    {
        var network = Get(query, "type") ?? "tcp";
        var security = Get(query, "security") ?? defaultSecurity;
        var stream = new JsonObject { ["network"] = network, ["security"] = security };

        if (security == "tls")
        {
            var tls = new JsonObject { ["fingerprint"] = Get(query, "fp") ?? "chrome" };
            Put(tls, "serverName", Get(query, "sni"));
            Put(tls, "echConfigList", Get(query, "ech"));
            Put(tls, "pinnedPeerCertSha256", Get(query, "pcs"));
            Put(tls, "verifyPeerCertByName", Get(query, "vcn"));
            if (Get(query, "alpn") is { } alpn)
            {
                tls["alpn"] = Strings(alpn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }

            stream["tlsSettings"] = tls;
        }
        else if (security == "reality")
        {
            var reality = new JsonObject { ["fingerprint"] = Get(query, "fp") ?? "chrome" };
            Put(reality, "serverName", Get(query, "sni"));
            Put(reality, "password", Get(query, "pbk"));
            Put(reality, "shortId", Get(query, "sid"));
            Put(reality, "mldsa65Verify", Get(query, "pqv"));
            Put(reality, "spiderX", Get(query, "spx"));
            stream["realitySettings"] = reality;
        }

        var host = Get(query, "host");
        var path = Get(query, "path");
        var header = Get(query, "headerType") is { } type && type != "none" ? type : null;
        switch (network)
        {
            case "tcp" or "raw" when header == "http":
                var request = new JsonObject { ["path"] = Strings((path ?? "/").Split(',')) };
                if (host is not null)
                {
                    request["headers"] = new JsonObject { ["Host"] = Strings(host.Split(',')) };
                }

                stream["rawSettings"] = new JsonObject { ["header"] = new JsonObject { ["type"] = "http", ["request"] = request } };
                break;
            case "ws":
                stream["wsSettings"] = HostAndPath(host, path);
                break;
            case "httpupgrade":
                stream["httpupgradeSettings"] = HostAndPath(host, path);
                break;
            case "xhttp" or "splithttp":
                var xhttp = HostAndPath(host, path);
                Put(xhttp, "mode", Get(query, "mode"));
                if (Get(query, "extra") is { } extra)
                {
                    xhttp["extra"] = Json(extra);
                }

                stream["xhttpSettings"] = xhttp;
                break;
            case "grpc":
                var grpc = new JsonObject { ["serviceName"] = Get(query, "serviceName") ?? "", ["multiMode"] = Get(query, "mode") == "multi" };
                Put(grpc, "authority", Get(query, "authority"));
                stream["grpcSettings"] = grpc;
                break;
            case "kcp" or "mkcp":
                if (header is not null || Get(query, "seed") is not null)
                {
                    // Xray reads these fields and does nothing with them: the connection would just hang.
                    throw new FormatException(L.T("xray.link.kcp", "This mKCP link uses the old seed or header, which Xray no longer supports: ask for a new link"));
                }

                var kcp = new JsonObject();
                foreach (var name in new[] { "mtu", "tti" })
                {
                    if (Get(query, name) is { } number)
                    {
                        kcp[name] = int.TryParse(number, out var value) ? value : throw Broken();
                    }
                }

                stream["kcpSettings"] = kcp;
                break;
        }

        if (Get(query, "fm") is { } mask)
        {
            stream["finalmask"] = Json(mask);
        }

        return stream;
    }

    private static JsonObject HostAndPath(string? host, string? path)
    {
        var settings = new JsonObject { ["path"] = path ?? "/" };
        Put(settings, "host", host);
        return settings;
    }

    private static void Put(JsonObject target, string name, string? value)
    {
        if (value is not null)
        {
            target[name] = value;
        }
    }

    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    private static JsonObject Json(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject ?? throw Broken();
        }
        catch (JsonException)
        {
            throw Broken();
        }
    }

    private static string? Get(Dictionary<string, string> query, string name) =>
        query.TryGetValue(name, out var value) && value.Length > 0 ? value : null;

    private static Dictionary<string, string> Query(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            if (equals > 0)
            {
                result.TryAdd(pair[..equals], Uri.UnescapeDataString(pair[(equals + 1)..]));
            }
        }

        return result;
    }

    internal static string Base64(string text)
    {
        text = text.Trim().Replace('-', '+').Replace('_', '/').TrimEnd('=');
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '=')));
        }
        catch (FormatException)
        {
            throw Broken();
        }
    }

    private static FormatException Broken() => new(L.T("xray.link.broken", "The link is damaged or incomplete: copy it again"));
}
