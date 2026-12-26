using System.Collections.Generic;
using Atoll.Core.Extensions;
using Atoll.Core.Languages;

namespace Atoll.Sdk;

/// <summary>
/// Contents of <c>plugin.json</c> in the plugin's folder (<c>plugins/&lt;folder&gt;/plugin.json</c>
/// next to the IDE).
/// </summary>
public sealed class PluginManifest
{
    /// <summary>Stable id, e.g. "git". Used to remember whether the plugin is enabled.</summary>
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>One line for the list of plugins, up to about 60 characters; without it, the first sentence of <see cref="Description"/>.</summary>
    public string Summary { get; set; } = "";

    public string Description { get; set; } = "";

    /// <summary>
    /// The picture in the list of plugins: SVG path data in a 24×24 box, drawn as a line in the theme's color, or up to
    /// three characters ("C#"). See <see cref="Atoll.Core.Plugins.PluginIcon"/>.
    /// </summary>
    public string Icon { get; set; } = "";

    /// <summary>What is new in <see cref="Version"/>: goes to the catalog, shown to those who are offered the update.</summary>
    public string Changes { get; set; } = "";

    /// <summary>
    /// Pictures of the plugin at work, up to <see cref="Atoll.Core.Plugins.PluginScreenshots.MaxCount"/>. Only the catalog uses them: the files are
    /// published next to it (tools/pack_plugins.py --screenshots), a package has none.
    /// </summary>
    public List<ManifestScreenshot> Screenshots { get; set; } = new();

    public string Version { get; set; } = "";

    /// <summary>
    /// The plugin API the plugin was written for (<see cref="IdeApi.Version"/>). An IDE that knows only
    /// older ones does not load it. Missing means 1.
    /// </summary>
    public int ApiVersion { get; set; } = 1;

    /// <summary>
    /// File name of the plugin's assembly in its folder, e.g. "GitPlugin.dll". Empty for a plugin
    /// that is only data, like a language pack (grammars, snippets, which language server to run).
    /// </summary>
    public string Assembly { get; set; } = "";

    /// <summary>Full name of the class that implements <see cref="IIdePlugin"/>; required with <see cref="Assembly"/>.</summary>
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
    /// tabs — see <see cref="Atoll.Core.Localization.ManifestTexts"/>); plugin.json itself is in English.
    /// </summary>
    public void Localize(Atoll.Core.Localization.Catalog catalog)
    {
        Name = Atoll.Core.Localization.ManifestTexts.Text(catalog, Atoll.Core.Localization.ManifestTexts.PluginName(Id), Name);
        Summary = Atoll.Core.Localization.ManifestTexts.Text(catalog, Atoll.Core.Localization.ManifestTexts.PluginSummary(Id), Summary);
        Description = Atoll.Core.Localization.ManifestTexts.Text(catalog, Atoll.Core.Localization.ManifestTexts.PluginDescription(Id), Description);
        Atoll.Core.Localization.ManifestTexts.Localize(Id, Contributes, catalog);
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

/// <summary>The version of the plugin API (Atoll.Sdk, plugin.json) this IDE speaks.</summary>
public static class IdeApi
{
    /// <summary>
    /// Raised when plugins written for it would not work in an older IDE; plugins declare it as <c>apiVersion</c>.
    /// 2: extensions as separate processes ("process" in plugin.json).
    /// 3: what in-process plugins got since: folder trust, the selection of a document, panels on the right
    /// and without the island title, MarkdownView, programs in terminal tabs (<see cref="IIdeHost.OpenTerminal"/>, <see cref="IIdeHost.AddTerminalLauncher"/>),
    /// the OS credential store in Atoll.Core (Atoll.Core.Security.WindowsSecretStore).
    /// A plugin using any of it declares 3, so an older IDE says "needs a newer IDE" instead of failing to load it.
    /// 4: UI languages — <c>contributes.localizations</c> (language packs) and the texts of plugins through
    /// Atoll.Core.Localization.L.
    /// 5: the shared look — <see cref="UI.Icons.View(string, double)"/> and its helpers, <see cref="UI.UiFont"/> (font sizes
    /// from the theme), new icons.
    /// 6: other plugins' settings for a language server (<see cref="IIdeHost.AddLanguageServerSettings"/>), the IDE's programs
    /// (<see cref="IIdeHost.FindTool"/>, <see cref="IIdeHost.EnsureToolAsync"/>), tools of several archives ("parts").
    /// 7: a proxy for the IDE and its processes (<see cref="IIdeHost.UseProxy"/>, <see cref="IIdeHost.ProxyChanged"/>).
    /// 8: several windows — stores that belong to all of them (Atoll.Core.Settings.SharedJson, SharedLock).
    /// </summary>
    public const int Version = 8;
}
