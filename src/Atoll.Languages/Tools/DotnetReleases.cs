using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Languages;
using Atoll.Core.Localization;

namespace Atoll.Languages.Tools;

/// <summary>An SDK found in .NET's release metadata: its version and the archive for one machine.</summary>
public sealed record DotnetSdkRelease(string Version, string Url, string Sha512);

/// <summary>
/// The newest .NET SDK of a channel from Microsoft's release metadata
/// (builds.dotnet.microsoft.com/dotnet/release-metadata/&lt;channel&gt;/releases.json): the archive's URL
/// and its SHA-512 come from there, so the download is checked like every other tool.
/// </summary>
public static class DotnetReleases
{
    public const string MetadataRoot = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/";

    /// <summary>
    /// The channel's latest SDK ("latest-sdk") and its .zip for <paramref name="rid"/> ("win-x64"), or null
    /// when the metadata has no such file. Only https links on Microsoft's .NET download hosts are taken.
    /// </summary>
    public static DotnetSdkRelease? PickLatestSdk(string releasesJson, string rid)
    {
        using var json = JsonDocument.Parse(releasesJson);
        var root = json.RootElement;
        var latest = root.TryGetProperty("latest-sdk", out var latestSdk) ? latestSdk.GetString() : null;
        if (!root.TryGetProperty("releases", out var releases) || releases.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var release in releases.EnumerateArray())
        {
            var sdks = release.TryGetProperty("sdks", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().ToList()
                : release.TryGetProperty("sdk", out var single) ? new() { single } : new();
            foreach (var sdk in sdks)
            {
                var version = sdk.TryGetProperty("version", out var v) ? v.GetString() : null;
                if (version is null || (latest is not null && version != latest))
                {
                    continue;
                }

                if (!sdk.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var file in files.EnumerateArray())
                {
                    var fileRid = file.TryGetProperty("rid", out var r) ? r.GetString() : null;
                    var url = file.TryGetProperty("url", out var u) ? u.GetString() : null;
                    var hash = file.TryGetProperty("hash", out var h) ? h.GetString() : null;
                    if (fileRid == rid && url is not null && hash is { Length: 128 } && IsTrusted(url)
                        && url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        return new DotnetSdkRelease(version, url, hash.ToLowerInvariant());
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Microsoft's .NET download hosts over https.</summary>
    public static bool IsTrusted(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && (uri.Host.Equals("builds.dotnet.microsoft.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("dotnetcli.azureedge.net", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("dotnetcli.blob.core.windows.net", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("download.visualstudio.microsoft.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>Looks the release up for this machine; the size comes from a HEAD request (0 when the server does not say).</summary>
    public static async Task<(DotnetSdkRelease Release, long Size)> FindLatestAsync(HttpClient http, string channel, CancellationToken cancellationToken)
    {
        var rid = ArchiveServer.PlatformKey() ?? throw new PlatformNotSupportedException(L.T("dotnet.unknownSystem", "unknown system"));
        var metadata = await http.GetStringAsync($"{MetadataRoot}{channel}/releases.json", cancellationToken);
        var release = PickLatestSdk(metadata, rid)
                      ?? throw new InvalidOperationException(L.T("dotnet.noSdk", "the .NET {0} metadata has no SDK for {1}", channel, rid));

        long size = 0;
        try
        {
            using var head = new HttpRequestMessage(HttpMethod.Head, release.Url);
            using var response = await http.SendAsync(head, cancellationToken);
            size = response.Content.Headers.ContentLength ?? 0;
        }
        catch (HttpRequestException)
        {
            // size unknown: the status bar shows the bytes only
        }

        return (release, size);
    }
}
