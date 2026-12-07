using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Toolchain;
using Atoll.Core.Localization;

namespace Atoll.Languages.Tools;

/// <summary>A Python runtime found in python.org's index: version, archive and its SHA-256.</summary>
public sealed record PythonRelease(string Version, string Url, string Sha256);

/// <summary>
/// The newest stable Python of a branch ("3.15") from the index the Python install manager itself uses
/// (www.python.org/ftp/python/index-windows.json): full runtimes as .zip with pip, venv, ssl and tkinter,
/// each with its SHA-256. The IDE unpacks one into its tools folder, like <c>py install --target</c>, without
/// installing the install manager or touching the registry.
/// </summary>
public static class PythonReleases
{
    public const string IndexUrl = "https://www.python.org/ftp/python/index-windows.json";

    /// <summary>The index's architecture suffix for this machine: "64", "arm64" or "32".</summary>
    public static string? ArchitectureSuffix(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "32",
        _ => null,
    };

    /// <summary>
    /// The newest stable release of the branch in one index page (id "pythoncore-&lt;branch&gt;-&lt;arch&gt;", tag
    /// without "-dev": no alphas, betas or release candidates), and the page's "next" link (or null).
    /// </summary>
    public static (PythonRelease? Release, string? Next) Pick(string indexJson, string branch, string architecture)
    {
        using var json = JsonDocument.Parse(indexJson);
        var root = json.RootElement;
        var next = root.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        if (!root.TryGetProperty("versions", out var versions) || versions.ValueKind != JsonValueKind.Array)
        {
            return (null, next);
        }

        var id = $"pythoncore-{branch}-{architecture}";
        PythonRelease? best = null;
        foreach (var entry in versions.EnumerateArray())
        {
            if (Text(entry, "id") != id || Text(entry, "tag") is not { } tag || tag.Contains("-dev", StringComparison.Ordinal))
            {
                continue;
            }

            var version = Text(entry, "sort-version");
            var url = Text(entry, "url");
            var sha256 = entry.TryGetProperty("hash", out var hash) && hash.ValueKind == JsonValueKind.Object ? Text(hash, "sha256") : null;
            if (version is null || url is null || sha256 is not { Length: 64 } || !IsTrusted(url) || !url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                || !ToolDefinition.IsSafeName(version))
            {
                continue;
            }

            if (best is null || VersionComparer.Instance.Compare(version, best.Version) > 0)
            {
                best = new PythonRelease(version, url, sha256.ToLowerInvariant());
            }
        }

        return (best, next);
    }

    /// <summary>python.org over https.</summary>
    public static bool IsTrusted(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("www.python.org", StringComparison.OrdinalIgnoreCase);

    /// <summary>Looks the branch up, following "next" pages (at most three), and asks the archive's size.</summary>
    public static async Task<(PythonRelease Release, long Size)> FindLatestAsync(HttpClient http, string branch, CancellationToken cancellationToken)
    {
        var architecture = ArchitectureSuffix(RuntimeInformation.OSArchitecture)
                           ?? throw new PlatformNotSupportedException(L.T("python.unknownArch", "unknown architecture"));
        var url = IndexUrl;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var page = 0; page < 3 && seen.Add(url); page++)
        {
            var (release, next) = Pick(await http.GetStringAsync(url, cancellationToken), branch, architecture);
            if (release is not null)
            {
                long size = 0;
                try
                {
                    using var head = new HttpRequestMessage(HttpMethod.Head, release.Url);
                    using var response = await http.SendAsync(head, cancellationToken);
                    size = response.Content.Headers.ContentLength ?? 0;
                }
                catch (HttpRequestException)
                {
                    // size unknown
                }

                return (release, size);
            }

            if (next is null || !Uri.TryCreate(new Uri(url), next, out var nextUri) || !IsTrusted(nextUri.AbsoluteUri))
            {
                break;
            }

            url = nextUri.AbsoluteUri;
        }

        throw new InvalidOperationException(L.T("python.noBuild", "the python.org index has no Python {0} for this system", branch));
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
