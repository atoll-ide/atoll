using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Atoll.Core.Localization;

namespace Atoll.Core.Languages;

/// <summary>
/// A package-lock.json a plugin ships for an npm server (docs/SECURITY.md, S6): every package of the tree
/// with its exact version, download address and SHA-512, so "npm ci" installs exactly that tree or nothing.
/// The IDE checks it before installing: its top-level packages are the server's, every package comes from
/// the npm registry with a hash.
/// </summary>
public sealed class NpmLock
{
    /// <summary>The only place packages may come from.</summary>
    public const string Registry = "https://registry.npmjs.org/";

    private NpmLock(JsonObject root, string hash)
    {
        Root = root;
        Hash = hash;
    }

    /// <summary>The parsed file.</summary>
    public JsonObject Root { get; }

    /// <summary>The first 12 hex digits of the file's SHA-256: a new lock installs into a new store folder.</summary>
    public string Hash { get; }

    /// <summary>The top-level packages: name → exact version.</summary>
    public IReadOnlyDictionary<string, string> Dependencies =>
        (Root["packages"]?[""]?["dependencies"] as JsonObject)?
            .Where(p => p.Value is JsonValue)
            .ToDictionary(p => p.Key, p => p.Value!.GetValue<string>(), StringComparer.Ordinal)
        ?? new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Every package of the tree: its path in node_modules and its entry.</summary>
    public IEnumerable<(string Path, JsonObject Entry)> Packages =>
        (Root["packages"] as JsonObject ?? new JsonObject())
            .Where(p => p.Key.Length > 0 && p.Value is JsonObject)
            .Select(p => (p.Key, (JsonObject)p.Value!));

    /// <summary>Reads a lock file, or null with the reason.</summary>
    public static (NpmLock? Lock, string? Problem) Load(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (JsonNode.Parse(bytes) is not JsonObject root)
            {
                return (null, L.T("npmLock.notObject", "{0} is not a package-lock.json", Path.GetFileName(path)));
            }

            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..12];
            return (new NpmLock(root, hash), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, L.T("npmLock.unreadable", "cannot read {0}: {1}", Path.GetFileName(path), ex.Message));
        }
    }

    /// <summary>"@scope/name@1.2.3" → ("@scope/name", "1.2.3"); without a version the version is "".</summary>
    public static (string Name, string Version) SplitPackage(string package)
    {
        var at = package.LastIndexOf('@');
        return at > 0 ? (package[..at], package[(at + 1)..]) : (package, "");
    }

    /// <summary>What is wrong with this lock for the server's packages; empty when it can be installed.</summary>
    public List<string> Problems(NpmServer npm)
    {
        var problems = new List<string>();
        if (Root["lockfileVersion"]?.GetValueKind() != JsonValueKind.Number || Root["lockfileVersion"]!.GetValue<int>() < 2)
        {
            problems.Add(L.T("npmLock.oldFormat", "the lock file is in an old format (lockfileVersion below 2)"));
        }

        var wanted = npm.Packages.Select(SplitPackage).ToDictionary(p => p.Name, p => p.Version, StringComparer.Ordinal);
        var locked = Dependencies;
        if (wanted.Count != locked.Count || wanted.Any(p => !locked.TryGetValue(p.Key, out var v) || v != p.Value))
        {
            problems.Add(L.T("npmLock.mismatch", "the lock file is for {0}, the server asks for {1}",
                string.Join(" ", locked.Select(p => p.Key + "@" + p.Value)), string.Join(" ", npm.Packages)));
        }

        foreach (var (path, entry) in Packages)
        {
            if (entry["link"]?.GetValueKind() == JsonValueKind.True)
            {
                problems.Add(L.T("npmLock.link", "{0} is a link to a folder, not a package from the registry", path));
                continue;
            }

            var resolved = entry["resolved"]?.GetValue<string>() ?? "";
            if (!resolved.StartsWith(Registry, StringComparison.Ordinal))
            {
                problems.Add(L.T("npmLock.source", "{0} does not come from the npm registry ({1})", path, resolved.Length > 0 ? resolved : "?"));
            }

            if (!(entry["integrity"]?.GetValue<string>() ?? "").StartsWith("sha512-", StringComparison.Ordinal))
            {
                problems.Add(L.T("npmLock.integrity", "{0} has no SHA-512 hash", path));
            }

        }

        return problems;
    }

    /// <summary>
    /// Packages that have an install script. Scripts do not run unless the server allows them, so each of these
    /// must work without its script: the tests hold the list of the ones checked.
    /// </summary>
    public IEnumerable<string> PackagesWithInstallScripts =>
        Packages.Where(p => p.Entry["hasInstallScript"]?.GetValueKind() == JsonValueKind.True).Select(p => p.Path);

    /// <summary>The package.json "npm ci" needs next to the lock: the lock's own name and top-level packages.</summary>
    public string PackageJson()
    {
        var json = new JsonObject
        {
            ["name"] = Root["name"]?.GetValue<string>() ?? "atoll-server",
            ["private"] = true,
            ["dependencies"] = new JsonObject(Dependencies.Select(p => new KeyValuePair<string, JsonNode?>(p.Key, p.Value))),
        };
        return json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }
}
