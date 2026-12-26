using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Plugins;

namespace Atoll.Core.Updates;

/// <summary>A release of the IDE newer than the running one: its version and the page to download it from.</summary>
public sealed record AvailableUpdate(string Version, string PageUrl)
{
    /// <summary>What is new in this version, from the release notes (Markdown); empty when they do not say.</summary>
    public string Notes { get; init; } = "";

    /// <summary>The files of the release, by name.</summary>
    public IReadOnlyDictionary<string, ReleaseFile> Files { get; init; } = new Dictionary<string, ReleaseFile>();
}

/// <summary>A file of a release: where to download it and its size in bytes.</summary>
public sealed record ReleaseFile(string Url, long Size);

/// <summary>
/// Whether a newer Atoll is out: the releases of the IDE's GitHub repository (the public API, no account; nothing
/// about the user is sent). Previews count too while the IDE itself is in preview — GitHub's "latest" leaves
/// them out, so the list is read. Drafts are ignored; tags are "v&lt;version&gt;".
/// </summary>
public static class UpdateCheck
{
    public const string ReleasesApi = "https://api.github.com/repos/atoll-ide/atoll/releases?per_page=10";

    /// <summary>Files of our releases are only taken from here.</summary>
    public const string DownloadsUrl = "https://github.com/atoll-ide/atoll/releases/download/";

    /// <summary>How often to ask GitHub at most.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    /// <exception cref="HttpRequestException">GitHub did not answer, or answered with an error (also "too many requests").</exception>
    public static async Task<AvailableUpdate?> FindAsync(HttpClient http, string currentVersion, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesApi);
        request.Headers.UserAgent.ParseAdd("Atoll-IDE");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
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
                    best = new AvailableUpdate(version, page)
                    {
                        Notes = NotesOf(release.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString()! : "", version),
                        Files = FilesOf(release),
                    };
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return best;
    }

    /// <summary>The section "## New in 1.2.3" of the notes, without its title.</summary>
    private static string NotesOf(string body, string version)
    {
        var lines = body.ReplaceLineEndings("\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.Trim().Equals("## New in " + version, StringComparison.OrdinalIgnoreCase));
        if (start < 0)
        {
            return "";
        }

        var end = Array.FindIndex(lines, start + 1, l => l.StartsWith("## ", StringComparison.Ordinal));
        return string.Join('\n', lines[(start + 1)..(end < 0 ? lines.Length : end)]).Trim();
    }

    private static Dictionary<string, ReleaseFile> FilesOf(JsonElement release)
    {
        var files = new Dictionary<string, ReleaseFile>(StringComparer.Ordinal);
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return files;
        }

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind == JsonValueKind.Object
                && asset.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                && asset.TryGetProperty("browser_download_url", out var url) && url.ValueKind == JsonValueKind.String
                && url.GetString()!.StartsWith(DownloadsUrl, StringComparison.Ordinal)
                && asset.TryGetProperty("size", out var size) && size.TryGetInt64(out var bytes) && bytes > 0)
            {
                files[name.GetString()!] = new ReleaseFile(url.GetString()!, bytes);
            }
        }

        return files;
    }
}
