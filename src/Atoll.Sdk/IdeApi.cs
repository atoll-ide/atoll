namespace Atoll.Sdk;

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
    /// 9: every plugin has its own libraries, native ones too (a separate load context); the promised part of
    /// Atoll.Core and Atoll.Languages is marked with [PluginApi] (docs/plugin-api.md). Edits for a moved file
    /// (<see cref="ILanguageFeatures.GetMoveEditsAsync"/>).
    /// 10: linters and formatters of the project beside the main language server — <c>whenPackages</c>,
    /// <c>pullDiagnostics</c>, <c>abbreviations</c>, <c>answers</c> of a server and <c>npm.script</c>;
    /// <see cref="ILanguageFeatures.FixAllAsync"/>. What names are (<see cref="ILanguageFeatures.GetSemanticTokensAsync"/>),
    /// hints inside the lines (<see cref="ILanguageFeatures.GetInlayHintsAsync"/>), unnecessary and deprecated code (<see cref="EditorDiagnostic.IsUnnecessary"/>).
    /// </summary>
    public const int Version = 10;

    /// <summary>
    /// The oldest API a plugin with an assembly may be written for. Raised only when something it could use is
    /// removed; plugins that are data or a separate process do not depend on it.
    /// </summary>
    public const int Oldest = 1;
}
