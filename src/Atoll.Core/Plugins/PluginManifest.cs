using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Atoll.Core.Extensions;
using Atoll.Core.Languages;
using Atoll.Core.Localization;

namespace Atoll.Core.Plugins;

/// <summary>
/// Contents of <c>plugin.json</c> in the plugin's folder (<c>plugins/&lt;folder&gt;/plugin.json</c>
/// next to the IDE).
/// </summary>
public sealed class PluginManifest
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// Reads a plugin.json and checks that the IDE can use it. Fields it does not know are passed over. The API
    /// version is looked at first: a plugin for a newer IDE may have anything in the rest.
    /// </summary>
    /// <exception cref="InvalidDataException">It cannot be used; the message is for the user.</exception>
    /// <exception cref="JsonException">Not JSON, or a field is of the wrong kind.</exception>
    public static PluginManifest Read(string json, ApiRange api)
    {
        using (var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }))
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(L.T("plugin.manifest.empty", "empty plugin.json"));
            }

            var version = 1;
            var runsInIde = false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Name.Equals("apiVersion", System.StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.Number)
                {
                    version = property.Value.TryGetInt32(out var number) ? number : 0;
                }
                else if (property.Name.Equals("assembly", System.StringComparison.OrdinalIgnoreCase))
                {
                    runsInIde = property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 };
                }
            }

            if (api.Problem(version, runsInIde) is { } problem)
            {
                throw new InvalidDataException(problem);
            }
        }

        var manifest = JsonSerializer.Deserialize<PluginManifest>(json, JsonOptions)!;
        if (manifest.Id.Length == 0)
        {
            throw new InvalidDataException(L.T("plugin.manifest.noId", "plugin.json has no id"));
        }

        if (manifest.Assembly.Length > 0 && manifest.EntryType.Length == 0)
        {
            throw new InvalidDataException(L.T("plugin.manifest.noEntryType", "plugin.json has assembly but no entryType"));
        }

        if (manifest.Process is { } process)
        {
            if (manifest.Assembly.Length > 0)
            {
                throw new InvalidDataException(L.T("plugin.manifest.assemblyAndProcess", "plugin.json has both assembly and process — it needs one of them"));
            }

            if (string.IsNullOrWhiteSpace(process.Command))
            {
                throw new InvalidDataException(L.T("plugin.manifest.noCommand", "plugin.json has no command in process"));
            }

            if (manifest.ApiVersion < 2)
            {
                throw new InvalidDataException(L.T("plugin.manifest.processApi", "process needs apiVersion 2"));
            }
        }

        if (!manifest.HasCode && manifest.Contributes is null or { IsEmpty: true })
        {
            throw new InvalidDataException(L.T("plugin.manifest.nothing", "plugin.json has neither assembly nor contributes"));
        }

        if (manifest.Name.Length == 0)
        {
            manifest.Name = manifest.Id;
        }

        return manifest;
    }

    /// <summary>Stable id, e.g. "git". Used to remember whether the plugin is enabled.</summary>
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>One line for the list of plugins, up to about 60 characters; without it, the first sentence of <see cref="Description"/>.</summary>
    public string Summary { get; set; } = "";

    public string Description { get; set; } = "";

    /// <summary>
    /// The picture in the list of plugins: SVG path data in a 24×24 box, drawn as a line in the theme's color, or up to
    /// three characters ("C#"). See <see cref="PluginIcon"/>.
    /// </summary>
    public string Icon { get; set; } = "";

    /// <summary>What is new in <see cref="Version"/>: goes to the catalog, shown to those who are offered the update.</summary>
    public string Changes { get; set; } = "";

    /// <summary>
    /// Pictures of the plugin at work, up to <see cref="PluginScreenshots.MaxCount"/>. Only the catalog uses them: the files are
    /// published next to it (tools/pack_plugins.py --screenshots), a package has none.
    /// </summary>
    public List<ManifestScreenshot> Screenshots { get; set; } = new();

    public string Version { get; set; } = "";

    /// <summary>
    /// The plugin API the plugin was written for (Atoll.Sdk.IdeApi.Version). An IDE that knows only
    /// older ones does not load it. Missing means 1.
    /// </summary>
    public int ApiVersion { get; set; } = 1;

    /// <summary>
    /// File name of the plugin's assembly in its folder, e.g. "GitPlugin.dll". Empty for a plugin
    /// that is only data, like a language pack (grammars, snippets, which language server to run).
    /// </summary>
    public string Assembly { get; set; } = "";

    /// <summary>Full name of the class that implements Atoll.Sdk.IIdePlugin; required with <see cref="Assembly"/>.</summary>
    public string EntryType { get; set; } = "";

    /// <summary>
    /// An extension that runs as a separate program (any language) and talks to the IDE over JSON-RPC.
    /// Needs <c>apiVersion</c> 2. Its commands and tabs are listed in <see cref="Contributes"/>.
    /// </summary>
    public ProcessSpec? Process { get; set; }

    /// <summary>When to start the extension's process by itself (<see cref="ActivationEvents"/>); otherwise on first use.</summary>
    public List<string> Activation { get; set; } = new();

    /// <summary>Languages, grammars, snippets and language servers the IDE uses without running plugin code; an extension's commands and tabs.</summary>
    public PluginContributions? Contributes { get; set; }

    /// <summary>Runs code: a .NET assembly inside the IDE or a program of its own.</summary>
    public bool HasCode => Assembly.Length > 0 || Process is not null;

    public bool IsProcess => Process is not null;

    /// <summary>Adds a language: listed in the "Языки" group of the plugins page.</summary>
    public bool IsLanguagePack => Contributes is { Languages.Count: > 0 };

    /// <summary>
    /// Puts the texts of the UI language into the manifest (name, description, programs, servers, runs, commands,
    /// tabs — see <see cref="ManifestTexts"/>); plugin.json itself is in English.
    /// </summary>
    public void Localize(Catalog catalog)
    {
        Name = ManifestTexts.Text(catalog, ManifestTexts.PluginName(Id), Name);
        Summary = ManifestTexts.Text(catalog, ManifestTexts.PluginSummary(Id), Summary);
        Description = ManifestTexts.Text(catalog, ManifestTexts.PluginDescription(Id), Description);
        ManifestTexts.Localize(Id, Contributes, catalog);
    }

    /// <summary>Adds a UI language (a translation of the IDE), not a programming language.</summary>
    public bool IsUiLanguagePack => Contributes is { Localizations.Count: > 0, Languages.Count: 0 } && !HasCode;
}

/// <summary>A picture in <see cref="PluginManifest.Screenshots"/>.</summary>
public sealed class ManifestScreenshot
{
    /// <summary>A .webp or .png file in the plugin's folder of screenshots: "changes.webp".</summary>
    public string File { get; set; } = "";

    /// <summary>What it shows, in a few words; screen readers read it.</summary>
    public string Caption { get; set; } = "";
}
