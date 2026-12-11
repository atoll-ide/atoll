using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atoll.Core.Localization;

namespace AgentsPlugin.Registry;

/// <summary>An agent started with <c>npx package@version args</c>: installed with npm into the IDE's folder instead.</summary>
public sealed record RegistryNpx(string Package, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string> Env)
{
    /// <summary>The package's name without the version: "@google/gemini-cli@0.73.0" → "@google/gemini-cli".</summary>
    [JsonIgnore]
    public string Name => Package.LastIndexOf('@') is var at and > 0 ? Package[..at] : Package;
}

/// <summary>An agent shipped as an archive for this platform; <see cref="Cmd"/> is the program inside it.</summary>
public sealed record RegistryBinary(string Archive, string Cmd, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string> Env, string? Sha256);

/// <summary>
/// One agent of the ACP registry (cdn.agentclientprotocol.com/registry/v1/latest/registry.json, format:
/// github.com/agentclientprotocol/registry FORMAT.md) as far as the IDE uses it: who makes it, its license, and how
/// it is installed on this platform. Saved as it is when the user adds the agent, so it keeps working offline and
/// on the version the user agreed to.
/// </summary>
public sealed record RegistryAgent(
    string Id,
    string Name,
    string Version,
    string? Description,
    IReadOnlyList<string> Authors,
    string? License,
    string? Website,
    RegistryNpx? Npx,
    RegistryBinary? Binary,
    bool HasUvx)
{
    /// <summary>Whether the IDE installs it here, and why not when it does not.</summary>
    [JsonIgnore]
    public string? CannotInstall =>
        Npx is not null ? null
        : Binary is { Sha256.Length: > 0 } ? null
        : Binary is not null ? L.T("agents.registry.noChecksum", "the registry gives no checksum for its download, so the IDE does not install it")
        : HasUvx ? L.T("agents.registry.uvx", "it is installed with Python's uv, which the IDE does not do yet")
        : L.T("agents.registry.noPlatform", "there is no download for this computer");
}

public static class AcpRegistry
{
    public const string Url = "https://cdn.agentclientprotocol.com/registry/v1/latest/registry.json";

    /// <summary>The ones the plugin has its own setup for (Codex with a found copy, Claude with an API key only).</summary>
    public static readonly IReadOnlySet<string> BuiltIn = new HashSet<string>(StringComparer.Ordinal) { "codex-acp", "claude-acp" };

    /// <summary>
    /// Which models an agent can work with, for the ones whose documentation says so (checked 11.12.2026: opencode.ai/docs/providers,
    /// docs.cline.bot provider pages, Qwen Code's model-providers page, Gemini CLI's authentication page). The registry
    /// itself has no such field; an agent not listed here is not described rather than guessed.
    /// </summary>
    public static string? Models(string id) => id switch
    {
        "opencode" or "opencode-v2" => L.T("agents.registry.models.opencode", "OpenRouter, local models (Ollama, LM Studio, any OpenAI-compatible server), Gemini API and others"),
        "cline" => L.T("agents.registry.models.cline", "OpenRouter, local models (Ollama, LM Studio), Gemini API and others"),
        "qwen-code" => L.T("agents.registry.models.qwen", "Qwen, OpenAI-compatible providers (OpenRouter, Ollama, LM Studio, vLLM), Gemini API"),
        "gemini" => L.T("agents.registry.models.gemini", "Google Gemini: an API key, a Google account or Vertex AI"),
        "grok-build" => L.T("agents.registry.models.grok", "xAI Grok"),
        _ => null,
    };

    /// <summary>The registry's name of this computer's platform: "windows-x86_64", "windows-aarch64"…</summary>
    public static string Platform()
    {
        var os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "darwin" : "linux";
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x86_64";
        return $"{os}-{arch}";
    }

    /// <summary>The agents of the registry in its order; entries the IDE cannot read are left out, not thrown.</summary>
    public static IReadOnlyList<RegistryAgent> Parse(string json, string platform)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("agents", out var agents) || agents.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<RegistryAgent>();
        foreach (var a in agents.EnumerateArray())
        {
            if (Str(a, "id") is not { Length: > 0 } id || !a.TryGetProperty("distribution", out var distribution))
            {
                continue;
            }

            RegistryNpx? npx = null;
            if (Obj(distribution, "npx") is { } n && Str(n, "package") is { Length: > 0 } package)
            {
                npx = new RegistryNpx(package, Strings(n, "args"), Map(n, "env"));
            }

            RegistryBinary? binary = null;
            if (Obj(distribution, "binary") is { } b && Obj(b, platform) is { } p
                && Str(p, "archive") is { Length: > 0 } archive && Str(p, "cmd") is { Length: > 0 } cmd)
            {
                binary = new RegistryBinary(archive, cmd, Strings(p, "args"), Map(p, "env"), Str(p, "sha256"));
            }

            list.Add(new RegistryAgent(id, Str(a, "name") ?? id, Str(a, "version") ?? "", Str(a, "description"),
                Strings(a, "authors").Select(Author).Where(x => x.Length > 0).ToList(), Str(a, "license"), Str(a, "website") ?? Str(a, "repository"),
                npx, binary, Obj(distribution, "uvx") is not null));
        }

        return list;
    }

    /// <summary>An author as shown: "Augment Code &lt;support@augmentcode.com&gt;" → "Augment Code" (no addresses in the list).</summary>
    public static string Author(string author) =>
        System.Text.RegularExpressions.Regex.Replace(author, @"\s*<[^>]*>", "").Trim();

    private static readonly JsonSerializerOptions SaveOptions = new() { WriteIndented = true };

    /// <summary>The agents the user added (kept in the plugin's data folder); unreadable — none.</summary>
    public static IReadOnlyList<RegistryAgent> LoadAdded(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<List<RegistryAgent>>(File.ReadAllText(file)) ?? [] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return [];
        }
    }

    public static void SaveAdded(string file, IEnumerable<RegistryAgent> agents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(agents.ToList(), SaveOptions));
        File.Move(temp, file, overwrite: true);
    }

    private static JsonElement? Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IReadOnlyList<string> Strings(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];

    private static IReadOnlyDictionary<string, string> Map(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object
            ? v.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).ToDictionary(p => p.Name, p => p.Value.GetString()!)
            : new Dictionary<string, string>();
}
