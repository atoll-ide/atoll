using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;
using Atoll.Core.Settings;

namespace Atoll.Languages.Lsp;

/// <summary>A Node.js release that can be downloaded: version and archive name.</summary>
public sealed record NodeRelease([property: Atoll.Core.PluginApi] string Version, string FileName)
{
    public string Url => $"{NodeRuntime.DistUrl}{Version}/{FileName}";
    public string ChecksumsUrl => $"{NodeRuntime.DistUrl}{Version}/SHASUMS256.txt";
}

/// <summary>
/// The IDE's own Node.js, shared by the language plugins whose servers are npm packages: downloaded
/// once from nodejs.org (the current LTS, checked against the published SHA-256) into
/// %APPDATA%\Atoll\runtime\node\&lt;version&gt;, so nothing has to be installed in the system.
/// Comes with npm, which installs the servers.
/// </summary>
public sealed class NodeRuntime
{
    public const string DistUrl = "https://nodejs.org/dist/";

    private readonly string _folder;

    [Atoll.Core.PluginApi]
    public NodeRuntime(string folder) => _folder = folder;

    public string Folder => _folder;

    /// <summary>node.exe of the newest downloaded version, or null.</summary>
    public string? NodePath => InstalledDirectory() is { } dir ? Path.Combine(dir, ExecutableName) : null;

    /// <summary>npm's entry script next to node, run as "node npm-cli.js ...".</summary>
    public string? NpmCliPath =>
        InstalledDirectory() is { } dir && Path.Combine(dir, "node_modules", "npm", "bin", "npm-cli.js") is var cli && File.Exists(cli)
            ? cli
            : null;

    [Atoll.Core.PluginApi]
    public bool IsInstalled => NodePath is not null && NpmCliPath is not null;

    private static string ExecutableName => OperatingSystem.IsWindows() ? "node.exe" : Path.Combine("bin", "node");

    private string? InstalledDirectory()
    {
        if (!Directory.Exists(_folder))
        {
            return null;
        }

        return Directory.EnumerateDirectories(_folder, "v*")
            .Where(d => File.Exists(Path.Combine(d, ExecutableName)))
            .OrderByDescending(d => ParseVersion(Path.GetFileName(d)))
            .FirstOrDefault();
    }

    /// <summary>"v26.13.1" → comparable version (unknown formats sort first).</summary>
    public static Version ParseVersion(string text) =>
        System.Version.TryParse(text.TrimStart('v'), out var version) ? version : new Version(0, 0);

    /// <summary>The archive kind nodejs.org publishes for this machine ("win-x64-zip"), or null when unsupported.</summary>
    public static string? PlatformKey()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null; // Windows first (see CLAUDE.md); other systems use their package managers for now
        }

        return RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "win-x64-zip",
            Architecture.Arm64 => "win-arm64-zip",
            Architecture.X86 => "win-x86-zip",
            _ => null,
        };
    }

    /// <summary>The newest LTS release in nodejs.org's index.json that has an archive for <paramref name="platformKey"/>.</summary>
    public static NodeRelease? PickLatestLts(string indexJson, string platformKey)
    {
        using var index = JsonDocument.Parse(indexJson);
        foreach (var release in index.RootElement.EnumerateArray())
        {
            var isLts = release.TryGetProperty("lts", out var lts) && lts.ValueKind == JsonValueKind.String;
            var hasFile = release.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array
                          && files.EnumerateArray().Any(f => f.GetString() == platformKey);
            if (isLts && hasFile && release.GetProperty("version").GetString() is { } version)
            {
                // "win-x64-zip" → node-v26.13.1-win-x64.zip
                var suffix = platformKey[..platformKey.LastIndexOf('-')];
                var extension = platformKey[(platformKey.LastIndexOf('-') + 1)..];
                return new NodeRelease(version, $"node-{version}-{suffix}.{extension}");
            }
        }

        return null;
    }

    /// <summary>The SHA-256 of <paramref name="fileName"/> in a SHASUMS256.txt, lower case, or null.</summary>
    public static string? FindChecksum(string checksums, string fileName)
    {
        foreach (var line in checksums.Split('\n'))
        {
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].Trim() == fileName)
            {
                return parts[0].ToLowerInvariant();
            }
        }

        return null;
    }

    /// <summary>Which release would be downloaded, and its size in bytes when the server tells it.</summary>
    [Atoll.Core.PluginApi]
    public static async Task<(NodeRelease Release, long? Size)> FindLatestAsync(HttpClient http, CancellationToken cancellationToken)
    {
        var platform = PlatformKey() ?? throw new PlatformNotSupportedException(L.T("node.noPlatform", "the IDE does not download Node.js for this system yet"));
        var index = await http.GetStringAsync(DistUrl + "index.json", cancellationToken);
        var release = PickLatestLts(index, platform) ?? throw new InvalidDataException(L.T("node.noLts", "nodejs.org has no LTS version for this system"));

        long? size = null;
        try
        {
            using var head = new HttpRequestMessage(HttpMethod.Head, release.Url);
            using var response = await http.SendAsync(head, cancellationToken);
            size = response.Content.Headers.ContentLength;
        }
        catch (HttpRequestException)
        {
            // size unknown: the question just does not mention it
        }

        return (release, size);
    }

    /// <summary>Downloads, checks the SHA-256 and unpacks a release. Returns an error message, or null.</summary>
    [Atoll.Core.PluginApi]
    public async Task<string?> InstallAsync(HttpClient http, NodeRelease release, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_folder);
        var archive = Path.Combine(_folder, release.FileName + ".download");
        var target = Path.Combine(_folder, release.Version);
        using var turn = await SharedLock.WaitForFileAsync(target + ".lock", cancellationToken);
        if (File.Exists(Path.Combine(target, ExecutableName)) && File.Exists(Path.Combine(target, "node_modules", "npm", "bin", "npm-cli.js")))
        {
            return null; // another window has just installed it
        }

        try
        {
            var checksums = await http.GetStringAsync(release.ChecksumsUrl, cancellationToken);
            var expected = FindChecksum(checksums, release.FileName);
            if (expected is null)
            {
                return L.T("node.noChecksum", "no checksum for {0}", release.FileName);
            }

            if (await VerifiedDownload.DownloadAsync(http, release.Url, expected, archive, cancellationToken) is { } error)
            {
                return error;
            }

            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }

            // The archive has one top folder (node-v26.13.1-win-x64): its contents become runtime\node\v26.13.1.
            await Task.Run(() => VerifiedDownload.Unpack(archive, ArchiveKind.Zip, target, release.FileName), cancellationToken);
            return File.Exists(Path.Combine(target, ExecutableName)) ? null : L.T("node.noExe", "the archive has no node.exe");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
        finally
        {
            TryDelete(archive);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }
}
