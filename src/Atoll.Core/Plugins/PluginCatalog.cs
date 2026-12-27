using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;

namespace Atoll.Core.Plugins;

/// <summary>One plugin in the catalog's <c>index.json</c>.</summary>
public sealed record CatalogEntry(
    string Id,
    string Name,
    string Description,
    string Version,
    int ApiVersion,
    bool IsLanguage,
    string Url,
    string Sha256,
    long Size)
{
    /// <summary>
    /// Files the plugin is for: extensions with the dot (".php") and whole file names ("Dockerfile"),
    /// lower case. Lets the IDE offer the plugin when such a file is opened; empty for older catalogs.
    /// </summary>
    public IReadOnlyList<string> Extensions { get; init; } = Array.Empty<string>();

    /// <summary>Language ids whose files the plugin's debuggers start (F5), to offer the plugin when nothing else can; empty for older catalogs.</summary>
    public IReadOnlyList<string> Debugs { get; init; } = Array.Empty<string>();

    /// <summary>One line about the plugin for lists; empty for older catalogs.</summary>
    public string Summary { get; init; } = "";

    /// <summary>See <see cref="PluginIcon"/>; empty for older catalogs.</summary>
    public string Icon { get; init; } = "";

    /// <summary>What is new in this version; empty if the plugin does not say.</summary>
    public string Changes { get; init; } = "";

    /// <summary>README.md in English, ready to show (<see cref="PluginReadme"/>); null for older catalogs.</summary>
    public string? Readme { get; init; }

    /// <summary>Pictures of the plugin at work, fetched only when its page is open; empty for older catalogs.</summary>
    public IReadOnlyList<CatalogScreenshot> Screenshots { get; init; } = Array.Empty<CatalogScreenshot>();

    /// <summary>A .NET assembly loaded into the IDE: depends on the oldest API the IDE works with (<see cref="ApiRange"/>).</summary>
    public bool RunsInIde { get; init; }

    /// <summary>A translation of the IDE, not a programming language.</summary>
    public bool IsUiLanguage { get; init; }

    /// <summary>Programs the plugin can install into the IDE's folder (from its plugin.json), for the first-run screen.</summary>
    public IReadOnlyList<CatalogTool> Tools { get; init; } = Array.Empty<CatalogTool>();
}

/// <summary>
/// A program of a catalog plugin (contributes.tools): id, name and download size per platform
/// ("win-x64" → bytes); a size of 0 or a missing platform means unknown.
/// </summary>
public sealed record CatalogTool(string Id, string Name, IReadOnlyDictionary<string, long> Sizes)
{
    public long SizeFor(string? platform) => platform is not null && Sizes.TryGetValue(platform, out var size) ? size : 0;
}

/// <summary>
/// A set of plugins for one kind of work ("Web", "C++", "Unity"…) on the first-run screen: the plugins it
/// installs and the programs it offers (each with its own check box, unchecked by default).
/// </summary>
public sealed record CatalogBundle(string Id, string Name, string Description, IReadOnlyList<string> Plugins, IReadOnlyList<string> Tools);

/// <summary>The catalog as read from <c>index.json</c>; entries that make no sense are left out.</summary>
public sealed record CatalogIndex(IReadOnlyList<CatalogEntry> Plugins, DateTime ReadAtUtc, string Source)
{
    /// <summary>The index came with a valid signature (always for a remote catalog; a local folder may be unsigned).</summary>
    public bool Signed { get; init; }

    /// <summary>Sets of plugins for the first-run screen; only plugins the catalog has are kept in them.</summary>
    public IReadOnlyList<CatalogBundle> Bundles { get; init; } = Array.Empty<CatalogBundle>();
}

/// <summary>
/// The plugin catalog: an <c>index.json</c> and <c>.zip</c> packages anywhere files can be fetched from —
/// a GitHub repository (raw file + Releases), any web address, or a folder on disk. No server program.
/// The last index read is kept, so the list is there without the internet.
/// </summary>
public sealed class PluginCatalog
{
    /// <summary>The format of index.json this IDE reads.</summary>
    public const int Format = 1;

    public const long MaxIndexBytes = 5 << 20;

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly string _cacheFolder;
    private readonly Func<string, CancellationToken, Task<Stream>> _open;
    private readonly IReadOnlyList<string> _trustedKeys;

    /// <param name="cacheFolder">Where the last index is kept.</param>
    /// <param name="open">How a URL or path is fetched; null — the web for http(s), the disk for the rest.</param>
    /// <param name="trustedKeys">Public keys a catalog's signature may be made with; null — <see cref="CatalogSignature.TrustedKeys"/>.</param>
    public PluginCatalog(string cacheFolder, Func<string, CancellationToken, Task<Stream>>? open = null, IReadOnlyList<string>? trustedKeys = null)
    {
        _cacheFolder = cacheFolder;
        _open = open ?? OpenDefault;
        _trustedKeys = trustedKeys ?? CatalogSignature.TrustedKeys;
        Screenshots = new PluginScreenshots(Path.Combine(cacheFolder, "screenshots"), _open);
    }

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var http = new HttpClient(Atoll.Core.Network.IdeProxy.CreateHandler()) { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("IDE-plugin-catalog/1"); // a generic name, nothing about the user
        return http;
    });

    private static async Task<Stream> OpenDefault(string location, CancellationToken cancellationToken)
    {
        // Plain http could be changed on the way (another index, another package, matching checksums):
        // a catalog and its packages come over https or from the disk (docs/SECURITY.md, S4).
        if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.Scheme == "http")
        {
            throw new InvalidDataException(L.T("catalog.httpsOnly", "the plugin catalog and packages are downloaded over https only"));
        }

        if (uri is { Scheme: "https" })
        {
            var response = await Http.Value.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStreamAsync(cancellationToken);
        }

        var path = uri is { IsFile: true } ? uri.LocalPath : location;
        return File.OpenRead(path);
    }

    /// <summary>The pictures of the catalog's plugins.</summary>
    public PluginScreenshots Screenshots { get; }

    private string CachePath => Path.Combine(_cacheFolder, "index.json");

    /// <summary>The index read last time (any source), or null.</summary>
    public CatalogIndex? Cached()
    {
        try
        {
            if (!File.Exists(CachePath))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(CachePath));
            var root = document.RootElement;
            var source = root.TryGetProperty("source", out var s) ? s.GetString() ?? "" : "";
            var readAt = root.TryGetProperty("readAtUtc", out var r) && r.TryGetDateTime(out var t) ? t : DateTime.MinValue;
            if (!root.TryGetProperty("index", out var index))
            {
                return null;
            }

            var raw = index.GetRawText();
            var plugins = Parse(raw, source);
            return new CatalogIndex(plugins, readAt, source) { Bundles = ParseBundles(raw, plugins) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// Fetches index.json from <paramref name="indexUrl"/>, checks its signature (index.json.sig next to it) and
    /// keeps a copy. A remote catalog without a valid signature by a trusted key is refused; a folder on this
    /// computer may be unsigned, but a signature that is there must be valid.
    /// </summary>
    /// <exception cref="InvalidDataException">The index could not be fetched, read or trusted; the message is for the user.</exception>
    public async Task<CatalogIndex> RefreshAsync(string indexUrl, CancellationToken cancellationToken)
    {
        var bytes = await FetchAsync(indexUrl, MaxIndexBytes, L.T("catalog.indexTooBig", "the plugin list is larger than 5 MB — that does not look like a catalog"), cancellationToken)
                    ?? throw new InvalidDataException(L.T("catalog.indexMissing", "could not get the plugin list: there is none at this address"));

        var remote = CatalogSignature.IsRemote(indexUrl);
        byte[]? signature;
        try
        {
            signature = await FetchAsync(indexUrl + CatalogSignature.Suffix, CatalogSignature.MaxSignatureBytes, L.T("catalog.signatureTooBig", "the signature file is too large"), cancellationToken);
        }
        catch (InvalidDataException) when (!remote)
        {
            signature = null; // a local folder without a signature: allowed
        }

        if (signature is null)
        {
            if (remote)
            {
                throw new InvalidDataException(L.T("catalog.unsigned", "the catalog is not signed — plugins are not installed from it (docs/SECURITY.md, S4)"));
            }
        }
        else if (CatalogSignature.Verify(bytes, System.Text.Encoding.UTF8.GetString(signature), _trustedKeys) is { } problem)
        {
            throw new InvalidDataException(L.T("catalog.untrusted", "the catalog cannot be trusted: {0}", problem));
        }

        var text = System.Text.Encoding.UTF8.GetString(bytes);
        var plugins = Parse(text, indexUrl);
        Screenshots.Forget(plugins);
        try
        {
            Directory.CreateDirectory(_cacheFolder);
            using var document = JsonDocument.Parse(text);
            var cache = new Dictionary<string, object>
            {
                ["source"] = indexUrl,
                ["readAtUtc"] = DateTime.UtcNow,
                ["index"] = document.RootElement,
            };
            File.WriteAllText(CachePath, JsonSerializer.Serialize(cache, WriteOptions));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Without a copy the list just is not there offline.
        }

        return new CatalogIndex(plugins, DateTime.UtcNow, indexUrl) { Bundles = ParseBundles(text, plugins), Signed = signature is not null };
    }

    /// <summary>
    /// The bytes at <paramref name="location"/>, at most <paramref name="max"/>; null when there is nothing there
    /// (404, no such file). Other failures become <see cref="InvalidDataException"/> with a message for the user.
    /// </summary>
    private async Task<byte[]?> FetchAsync(string location, long max, string tooBig, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await _open(location, cancellationToken);
            using var limited = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (limited.Length + read > max)
                {
                    throw new InvalidDataException(tooBig);
                }

                limited.Write(buffer, 0, read);
            }

            return limited.ToArray();
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException
                                      or NotSupportedException or ArgumentException)
        {
            if (e is TaskCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new InvalidDataException(L.T("catalog.fetchFailed", "could not get the plugin list: {0}", e.Message));
        }
    }

    /// <summary>
    /// Reads index.json. Relative package URLs are resolved against <paramref name="indexUrl"/> (a catalog in
    /// a folder can say just "lang-php-1.0.0.zip").
    /// </summary>
    /// <exception cref="InvalidDataException">Not a catalog this IDE can read.</exception>
    public static List<CatalogEntry> Parse(string json, string indexUrl)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException e)
        {
            throw new InvalidDataException(L.T("catalog.notJson", "the plugin list is not JSON ({0})", e.Message));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("plugins", out var plugins) || plugins.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException(L.T("catalog.notCatalog", "this is not a plugin catalog: there is no plugins list"));
            }

            if (root.TryGetProperty("format", out var format) && format.TryGetInt32(out var f) && f > Format)
            {
                throw new InvalidDataException(L.T("catalog.newerFormat", "the catalog has a newer format — update the IDE"));
            }

            var result = new List<CatalogEntry>();
            foreach (var item in plugins.EnumerateArray())
            {
                if (ReadEntry(item, indexUrl) is { } entry && result.All(e => e.Id != entry.Id))
                {
                    result.Add(entry);
                }
            }

            return result;
        }
    }

    /// <summary>
    /// The "bundles" of index.json. Plugins the catalog does not have are dropped from a bundle (it may list
    /// one released later), and so are programs none of its plugins has; a bundle left without plugins is dropped.
    /// </summary>
    public static List<CatalogBundle> ParseBundles(string json, IReadOnlyList<CatalogEntry> plugins)
    {
        var result = new List<CatalogBundle>();
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("bundles", out var bundles) || bundles.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var item in bundles.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || Str(item, "id") is not { Length: > 0 } id || result.Any(b => b.Id == id))
                {
                    continue;
                }

                var members = Strings(item, "plugins").Where(p => plugins.Any(e => e.Id == p)).Distinct().ToList();
                if (members.Count == 0)
                {
                    continue;
                }

                var offered = plugins.Where(e => members.Contains(e.Id)).SelectMany(e => e.Tools).Select(t => t.Id).ToHashSet();
                var tools = Strings(item, "tools").Where(offered.Contains).Distinct().ToList();
                var bundleName = Str(item, "name") is { Length: > 0 } name ? name : id;
                result.Add(new CatalogBundle(id, ManifestTexts.Text(L.Current, ManifestTexts.BundleName(id), bundleName),
                    ManifestTexts.Text(L.Current, ManifestTexts.BundleDescription(id), Str(item, "description") ?? ""), members, tools));
            }
        }
        catch (JsonException)
        {
            // Parse has already said what is wrong with the index; without bundles there is just no first-run choice.
        }

        return result;
    }

    private static IEnumerable<string> Strings(JsonElement item, string name) =>
        item.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Where(v => v.Length is > 0 and < 100)
            : Enumerable.Empty<string>();

    private static List<CatalogTool> ReadTools(JsonElement item, string pluginId)
    {
        var tools = new List<CatalogTool>();
        if (!item.TryGetProperty("tools", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return tools;
        }

        foreach (var tool in array.EnumerateArray())
        {
            if (tool.ValueKind != JsonValueKind.Object || Str(tool, "id") is not { Length: > 0 } id || tools.Any(t => t.Id == id))
            {
                continue;
            }

            var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (tool.TryGetProperty("sizes", out var map) && map.ValueKind == JsonValueKind.Object)
            {
                foreach (var platform in map.EnumerateObject())
                {
                    if (platform.Value.TryGetInt64(out var bytes) && bytes > 0)
                    {
                        sizes[platform.Name] = bytes;
                    }
                }
            }

            tools.Add(new CatalogTool(id, ManifestTexts.Text(L.Current, ManifestTexts.ToolName(pluginId, id), (Str(tool, "name") is { Length: > 0 } name ? name : id)), sizes));
        }

        return tools;
    }

    /// <summary>"screenshots" of an entry. Their files are relative to the index: a picture is never fetched from another server.</summary>
    private static List<CatalogScreenshot> ReadScreenshots(JsonElement item, string pluginId, string indexUrl)
    {
        var result = new List<CatalogScreenshot>();
        if (!item.TryGetProperty("screenshots", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var shot in array.EnumerateArray())
        {
            if (result.Count == PluginScreenshots.MaxCount)
            {
                break;
            }

            if (shot.ValueKind != JsonValueKind.Object || Str(shot, "file") is not { Length: > 0 and < 200 } file || file.Contains(':') || file.Contains("..")
                || Str(shot, "sha256") is not { Length: 64 } sha || !sha.All(Uri.IsHexDigit) || Resolve(indexUrl, file) is not { } url)
            {
                continue;
            }

            var name = Path.GetFileNameWithoutExtension(file);
            result.Add(new CatalogScreenshot(url, sha.ToLowerInvariant(),
                ManifestTexts.Text(L.Current, ManifestTexts.Screenshot(pluginId, name), Str(shot, "caption") ?? "")));
        }

        return result;
    }

    private static CatalogEntry? ReadEntry(JsonElement item, string indexUrl)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var id = Str(item, "id") ?? "";
        var url = Str(item, "url") ?? "";
        var sha = (Str(item, "sha256") ?? "").Trim().ToLowerInvariant();
        if (!PluginPackage.IsValidId(id) || url.Length == 0 || sha.Length != 64 || !sha.All(Uri.IsHexDigit))
        {
            return null; // without a checksum a package is never offered
        }

        if (Resolve(indexUrl, url) is not { } resolved)
        {
            return null;
        }

        var api = item.TryGetProperty("apiVersion", out var a) && a.TryGetInt32(out var parsed) ? parsed : 1;
        var size = item.TryGetProperty("size", out var z) && z.TryGetInt64(out var bytes) && bytes > 0 ? bytes : 0;
        var extensions = new List<string>();
        if (item.TryGetProperty("extensions", out var ext) && ext.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in ext.EnumerateArray())
            {
                if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 and < 100 } value)
                {
                    extensions.Add(value.Trim().ToLowerInvariant());
                }
            }
        }

        // The catalog is written in English, like plugin.json; the UI language comes from the language packs.
        var pluginName = Str(item, "name") is { Length: > 0 } name ? name : id;
        return new CatalogEntry(id, ManifestTexts.Text(L.Current, ManifestTexts.PluginName(id), pluginName),
            ManifestTexts.Text(L.Current, ManifestTexts.PluginDescription(id), Str(item, "description") ?? ""),
            Str(item, "version") ?? "", api, Str(item, "kind") == "language" || id.StartsWith("lang-", StringComparison.Ordinal),
            resolved, sha, size)
        {
            Extensions = extensions,
            RunsInIde = Str(item, "code") == "ide",
            Debugs = Strings(item, "debugs").ToList(),
            Tools = ReadTools(item, id),
            Summary = ManifestTexts.Text(L.Current, ManifestTexts.PluginSummary(id), Str(item, "summary") ?? ""),
            Icon = Str(item, "icon") ?? "",
            Changes = ManifestTexts.Text(L.Current, ManifestTexts.PluginChanges(id, Str(item, "version") ?? ""), Str(item, "changes") ?? ""),
            Readme = PluginReadme.Prepare(Str(item, "readme")),
            Screenshots = ReadScreenshots(item, id, indexUrl),
            IsUiLanguage = Str(item, "kind") == "locale" || id.StartsWith("locale-", StringComparison.Ordinal),
        };
    }

    /// <summary>
    /// An absolute https URL, or a path next to the index; null for anything else (http:, javascript:, ftp:…).
    /// A local file only for a catalog on the disk: an index from the internet cannot point at the user's files.
    /// </summary>
    private static string? Resolve(string indexUrl, string url)
    {
        var indexIsRemote = Uri.TryCreate(indexUrl, UriKind.Absolute, out var baseUri) && baseUri.Scheme is "http" or "https";
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute) && absolute.Scheme.Length > 1)
        {
            return absolute.Scheme == "https" || (absolute.IsFile && !indexIsRemote) ? absolute.ToString() : null;
        }

        if (url.Contains(':') || url.StartsWith('/') || url.StartsWith('\\'))
        {
            return null;
        }

        if (baseUri is { Scheme: "https" or "file" })
        {
            return new Uri(baseUri, url).ToString();
        }

        if (indexIsRemote)
        {
            return null; // next to an http index: http too
        }

        // The index is a path on disk.
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(indexUrl))!, url));
    }

    /// <summary>
    /// Downloads the package into <paramref name="folder"/> and checks its SHA-256 (and size, if the catalog
    /// gives it). Returns the file; a file that does not match is deleted.
    /// </summary>
    /// <exception cref="InvalidDataException">Not downloaded or not the expected file; the message is for the user.</exception>
    public async Task<string> DownloadAsync(CatalogEntry entry, string folder, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{entry.Id}-{Guid.NewGuid():N}.zip");
        var limit = entry.Size > 0 ? entry.Size : PluginPackage.MaxUnpackedBytes;
        try
        {
            using var sha = SHA256.Create();
            await using (var stream = await _open(entry.Url, cancellationToken))
            await using (var file = File.Create(path))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    total += read;
                    if (total > limit)
                    {
                        throw new InvalidDataException(L.T("catalog.fileTooBig", "the file is larger than the catalog promises"));
                    }

                    sha.TransformBlock(buffer, 0, read, null, 0);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    progress?.Report(total);
                }
            }

            sha.TransformFinalBlock([], 0, 0);
            var actual = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
            if (actual != entry.Sha256)
            {
                throw new InvalidDataException(L.T("catalog.checksumMismatch", "the file is damaged or was replaced: the checksum does not match"));
            }

            return path;
        }
        catch (Exception e)
        {
            TryDelete(path);
            if (e is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw e is InvalidDataException ? e : new InvalidDataException(L.T("catalog.downloadFailed", "could not download: {0}", e.Message));
        }
    }

    /// <summary>
    /// Why a downloaded package is not what the catalog promised, or null when it is: another plugin,
    /// or another version (installing it anyway would offer the same "update" again forever).
    /// </summary>
    public static string? Mismatch(CatalogEntry entry, PackageInfo package)
    {
        if (package.Id != entry.Id)
        {
            return L.T("catalog.wrongPlugin", "the archive has the plugin “{0}”, but the catalog promised “{1}”", package.Id, entry.Id);
        }

        if (CompareVersions(package.Version, entry.Version) != 0)
        {
            return L.T("catalog.wrongVersion", "the archive has version {0}, but the catalog promised {1}", package.Version, entry.Version);
        }

        return null;
    }

    /// <summary>
    /// 1.10.0 is newer than 1.9.2. Parts are compared as numbers where they are numbers; a suffix
    /// ("1.0.0-beta") makes it older than the plain one.
    /// </summary>
    public static int CompareVersions(string a, string b)
    {
        static (long[] Parts, string Suffix) Split(string v)
        {
            var dash = v.IndexOf('-');
            var main = dash < 0 ? v : v[..dash];
            var parts = main.Split('.').Select(p => long.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).ToArray();
            return (parts, dash < 0 ? "" : v[(dash + 1)..]);
        }

        var (pa, sa) = Split(a.Trim().TrimStart('v', 'V'));
        var (pb, sb) = Split(b.Trim().TrimStart('v', 'V'));
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : 0;
            var y = i < pb.Length ? pb[i] : 0;
            if (x != y)
            {
                return x.CompareTo(y);
            }
        }

        if (sa.Length == 0 && sb.Length == 0)
        {
            return 0;
        }

        if (sa.Length == 0 || sb.Length == 0)
        {
            return sa.Length == 0 ? 1 : -1; // the release is newer than its pre-release
        }

        return string.CompareOrdinal(sa, sb);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
