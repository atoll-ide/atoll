using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Atoll.Core.Localization;

namespace XrayPlugin.Core;

/// <summary>
/// The config Xray is started with. Of a config the user pasted only the way out is taken (outbounds, routing,
/// dns…): the only thing that listens is our http proxy on 127.0.0.1, and nothing is written to log files.
/// </summary>
public static class XrayConfig
{
    private static readonly string[] Kept = ["outbounds", "routing", "dns", "fakedns", "policy", "observatory", "burstObservatory"];
    private static readonly string[] NotProxies = ["freedom", "blackhole", "dns", "loopback"];
    private static readonly string[] SecretFields = ["id", "password", "encryption", "publicKey", "shortId", "mldsa65Verify", "secretKey", "preSharedKey", "pass", "seed"];

    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>What the user pasted — links, one per line, or a client config — as profiles.</summary>
    /// <exception cref="FormatException">With a message for the user.</exception>
    public static IReadOnlyList<XrayProfile> Import(string text, string? fileName = null)
    {
        text = text.Trim().TrimStart('\uFEFF');
        if (text.StartsWith('{'))
        {
            var config = Parse(text);
            var name = config["remarks"] is JsonValue remarks ? remarks.ToString() : fileName;
            return [new XrayProfile(NewId(), string.IsNullOrWhiteSpace(name) ? L.T("xray.profile.config", "Xray config") : name, Client(config).ToJsonString())];
        }

        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
        {
            throw new FormatException(L.T("xray.link.unknown", "Not a vless, vmess, trojan or ss link"));
        }

        return lines.Select(ShareLinks.Parse)
            .Select(s => new XrayProfile(NewId(), s.Name, new JsonObject { ["outbounds"] = new JsonArray(s.Outbound) }.ToJsonString()))
            .ToList();
    }

    /// <summary>The config to run a profile with, listening on 127.0.0.1:<paramref name="port"/>.</summary>
    public static string Build(string content, int port)
    {
        var source = Parse(content);
        var config = Client(source);
        config["log"] = new JsonObject { ["access"] = "none", ["loglevel"] = "warning" };
        config["inbounds"] = new JsonArray(new JsonObject
        {
            ["tag"] = source["atollInbound"]?.ToString() ?? "atoll",
            ["listen"] = "127.0.0.1",
            ["port"] = port,
            ["protocol"] = "http",
        });
        config.Remove("atollInbound");
        return config.ToJsonString();
    }

    /// <summary>The secrets of a config, to be hidden in what Xray prints.</summary>
    public static IReadOnlyList<string> Secrets(string content)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (var (name, value) in o)
                    {
                        if (value is JsonValue v && v.GetValueKind() == JsonValueKind.String && SecretFields.Contains(name)
                            && v.ToString() is { Length: >= 6 } secret)
                        {
                            found.Add(secret);
                        }

                        Walk(value);
                    }

                    break;
                case JsonArray a:
                    foreach (var item in a)
                    {
                        Walk(item);
                    }

                    break;
            }
        }

        Walk(Parse(content));
        return found.OrderByDescending(s => s.Length).ToList();
    }

    private static JsonObject Client(JsonObject config)
    {
        var outbounds = (config["outbounds"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        if (!outbounds.Any(o => o["protocol"]?.ToString() is { } protocol && !NotProxies.Contains(protocol)))
        {
            throw new FormatException(L.T("xray.config.noServer", "The config has no outbound to a server: it looks like a server's config, a client's one is needed"));
        }

        var client = new JsonObject();
        foreach (var name in Kept)
        {
            if (config[name] is { } part)
            {
                client[name] = part.DeepClone();
            }
        }

        // Routing rules may name the inbound of the pasted config: ours takes its place and its name.
        var tag = config["atollInbound"]?.ToString()
                  ?? (config["inbounds"] as JsonArray)?.OfType<JsonObject>()
                      .FirstOrDefault(i => i["protocol"]?.ToString() is "http" or "socks" or "mixed")?["tag"]?.ToString();
        if (tag is not null)
        {
            client["atollInbound"] = tag;
        }

        return client;
    }

    private static JsonObject Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text, null, Lenient) as JsonObject ?? throw Broken();
        }
        catch (JsonException)
        {
            throw Broken();
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static FormatException Broken() => new(L.T("xray.config.broken", "The config is not valid JSON"));
}
