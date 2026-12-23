using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;

namespace XrayPlugin.Core;

/// <summary>An address a provider gives its servers at. The address is a secret, like a link.</summary>
public sealed record XraySubscription(string Id, string Name, string Url);

/// <summary>What a subscription gave; <see cref="Skipped"/> — entries of kinds the plugin does not know (Hysteria, TUIC…).</summary>
public sealed record SubscriptionContent(string? Title, IReadOnlyList<XrayProfile> Servers, int Skipped);

/// <summary>
/// Reads subscriptions: links one per line, the same in base64 (the usual form), or Xray client configs in JSON.
/// Errors never contain the address.
/// </summary>
public static class SubscriptionReader
{
    private const int MaxSize = 5 * 1024 * 1024;

    /// <summary>One web address and nothing else.</summary>
    public static bool IsAddress(string text)
    {
        text = text.Trim();
        return !text.Any(char.IsWhiteSpace)
               && (text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
    }

    /// <exception cref="FormatException">With a message for the user.</exception>
    public static async Task<SubscriptionContent> FetchAsync(HttpClient http, string address, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "https")
        {
            // Over plain http anyone on the way reads the servers' keys or puts in their own server.
            throw new FormatException(L.T("xray.sub.httpsOnly", "Subscriptions are read over https only"));
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("Atoll-Xray/1"); // providers show browsers a web page instead
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new FormatException(L.T("xray.sub.refused", "The provider refused: error {0}. The subscription may have ended, or the address is wrong", (int)response.StatusCode));
            }

            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            using var body = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, limit.Token)) > 0)
            {
                if (body.Length + read > MaxSize)
                {
                    throw NotServers();
                }

                body.Write(buffer, 0, read);
            }

            var content = Parse(Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length));
            return content with { Title = response.Headers.TryGetValues("profile-title", out var titles) ? Title(titles.First()) : null };
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new FormatException(L.T("xray.sub.noAnswer", "The subscription's site does not answer: {0}", uri.Host), ex);
        }
    }

    /// <exception cref="FormatException">No servers in it.</exception>
    public static SubscriptionContent Parse(string text)
    {
        text = text.Trim().TrimStart('\uFEFF');
        if (text.StartsWith('[') || text.StartsWith('{'))
        {
            return ParseConfigs(text);
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            try
            {
                text = ShareLinks.Base64(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));
            }
            catch (FormatException)
            {
                throw NotServers();
            }
        }

        if (text.TrimStart().StartsWith('<'))
        {
            throw NotServers(); // a web page
        }

        var servers = new List<XrayProfile>();
        var skipped = 0;
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l.Contains("://", StringComparison.Ordinal)))
        {
            try
            {
                servers.AddRange(XrayConfig.Import(line));
            }
            catch (FormatException)
            {
                skipped++;
            }
        }

        return servers.Count > 0 ? new SubscriptionContent(null, servers, skipped) : throw NoneKnown(skipped);
    }

    private static SubscriptionContent ParseConfigs(string text)
    {
        JsonNode? json;
        try
        {
            json = JsonNode.Parse(text, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            throw NotServers();
        }

        var servers = new List<XrayProfile>();
        var skipped = 0;
        foreach (var config in json is JsonArray list ? list.OfType<JsonObject>() : [json!.AsObject()])
        {
            try
            {
                servers.AddRange(XrayConfig.Import(config.ToJsonString()));
            }
            catch (FormatException)
            {
                skipped++;
            }
        }

        return servers.Count > 0 ? new SubscriptionContent(null, servers, skipped) : throw NoneKnown(skipped);
    }

    /// <summary>
    /// New servers of a subscription in place of <paramref name="old"/>: a server with the same name keeps its id,
    /// so it stays the chosen one.
    /// </summary>
    public static IReadOnlyList<XrayProfile> Merge(IEnumerable<XrayProfile> old, IEnumerable<XrayProfile> fresh, string subscriptionId)
    {
        var ids = old.GroupBy(p => p.Name).ToDictionary(g => g.Key, g => new Queue<string>(g.Select(p => p.Id)));
        return fresh.Select(p => p with
        {
            Id = ids.TryGetValue(p.Name, out var known) && known.TryDequeue(out var id) ? id : p.Id,
            SubscriptionId = subscriptionId,
        }).ToList();
    }

    /// <summary>The provider's name for itself: plain or "base64:…".</summary>
    private static string? Title(string header)
    {
        try
        {
            header = header.StartsWith("base64:", StringComparison.OrdinalIgnoreCase) ? ShareLinks.Base64(header[7..]) : header;
        }
        catch (FormatException)
        {
            return null;
        }

        header = string.Concat(header.Where(c => !char.IsControl(c))).Trim();
        return header.Length == 0 ? null : header.Length > 60 ? header[..60] : header;
    }

    private static FormatException NotServers() => new(L.T("xray.sub.notServers", "There is no list of servers at this address"));

    private static FormatException NoneKnown(int skipped) => skipped == 0
        ? NotServers()
        : new(L.T("xray.sub.noneKnown", "The subscription has no vless, vmess, trojan or ss servers"));
}
