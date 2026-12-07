using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Plugins;

namespace Atoll.Core.Updates;

/// <summary>A release of the IDE newer than the running one: its version and the page to download it from.</summary>
public sealed record AvailableUpdate(string Version, string PageUrl);

/// <summary>
/// Whether a newer Atoll is out: the releases of the IDE's GitHub repository (the public API, no account; nothing
/// about the user is sent). Previews count too while the IDE itself is in preview — GitHub's "latest" leaves
/// them out, so the list is read. Drafts are ignored; tags are "v&lt;version&gt;".
/// </summary>
public static class UpdateCheck
{
    public const string ReleasesApi = "https://api.github.com/repos/atoll-ide/atoll/releases?per_page=10";

    /// <summary>How often to ask GitHub at most.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    public static async Task<AvailableUpdate?> FindAsync(HttpClient http, string currentVersion, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesApi);
        request.Headers.UserAgent.ParseAdd("Atoll-IDE");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        return Newest(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false), currentVersion);
    }

    /// <summary>The newest release in GitHub's list that is newer than <paramref name="currentVersion"/>, or null.</summary>
    public static AvailableUpdate? Newest(string json, string currentVersion)
    {
        AvailableUpdate? best = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var release in document.RootElement.EnumerateArray())
            {
                if (release.ValueKind != JsonValueKind.Object
                    || release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True
                    || !release.TryGetProperty("tag_name", out var tag) || tag.GetString() is not { Length: > 1 } name
                    || !release.TryGetProperty("html_url", out var url) || url.GetString() is not { } page
                    || !page.StartsWith("https://github.com/", StringComparison.Ordinal))
                {
                    continue;
                }

                var version = name.TrimStart('v', 'V');
                if (PluginCatalog.CompareVersions(version, currentVersion) > 0
                    && (best is null || PluginCatalog.CompareVersions(version, best.Version) > 0))
                {
                    best = new AvailableUpdate(version, page);
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return best;
    }
}
