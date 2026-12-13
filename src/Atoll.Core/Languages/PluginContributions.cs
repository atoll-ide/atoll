using System.Collections.Generic;
using Atoll.Core.Extensions;

namespace Atoll.Core.Languages;

/// <summary>
/// The "contributes" section of a plugin's plugin.json: data the IDE uses without running any
/// plugin code. The shape follows the "contributes" section of a VS Code extension's package.json,
/// so languages, grammars and snippets can be taken from there almost as they are.
/// Paths are relative to the plugin's folder.
/// </summary>
public sealed class PluginContributions
{
    public List<LanguageContribution> Languages { get; set; } = new();

    public List<GrammarContribution> Grammars { get; set; } = new();

    public List<SnippetContribution> Snippets { get; set; } = new();

    /// <summary>Language servers (LSP) for the plugin's languages.</summary>
    public List<ServerDefinition> LanguageServers { get; set; } = new();

    /// <summary>Commands of an extension (a plugin with "process") in the command palette.</summary>
    public List<CommandContribution> Commands { get; set; } = new();

    /// <summary>Tabs of an extension, drawn by the IDE from the data the extension sends.</summary>
    public List<ViewContribution> Views { get; set; } = new();

    /// <summary>Programs the plugin's languages need (PHP, Python, CMake…), installed by the IDE on request.</summary>
    public List<Atoll.Core.Toolchain.ToolDefinition> Tools { get; set; } = new();

    /// <summary>How ▶ runs a file of the plugin's languages.</summary>
    public List<Atoll.Core.Running.RunnerContribution> Runners { get; set; } = new();

    /// <summary>Debuggers (debug adapters) for the plugin's languages.</summary>
    public List<Atoll.Core.Debugging.DebuggerContribution> Debuggers { get; set; } = new();

    /// <summary>UI languages (a language pack), or translations of the plugin's own texts.</summary>
    public List<Atoll.Core.Localization.LocalizationContribution> Localizations { get; set; } = new();

    public bool IsEmpty => Languages.Count == 0 && Grammars.Count == 0 && Snippets.Count == 0 && LanguageServers.Count == 0
                           && Commands.Count == 0 && Views.Count == 0 && Tools.Count == 0 && Runners.Count == 0
                           && Debuggers.Count == 0 && Localizations.Count == 0;
}

/// <summary>A language: its id (LSP / VS Code language id) and which files belong to it.</summary>
public sealed class LanguageContribution
{
    /// <summary>E.g. "typescript".</summary>
    public string Id { get; set; } = "";

    /// <summary>Readable names; the first one is shown in the status bar.</summary>
    public List<string> Aliases { get; set; } = new();

    /// <summary>With the dot: ".ts".</summary>
    public List<string> Extensions { get; set; } = new();

    /// <summary>Whole file names: "Dockerfile".</summary>
    public List<string> Filenames { get; set; } = new();

    /// <summary>A VS Code language-configuration.json (comments, brackets, auto-closing pairs).</summary>
    public string? Configuration { get; set; }
}

/// <summary>A TextMate grammar (.tmLanguage.json) for a language, or one only included by other grammars.</summary>
public sealed class GrammarContribution
{
    /// <summary>The language highlighted with this grammar; null for a grammar only used through includes.</summary>
    public string? Language { get; set; }

    /// <summary>E.g. "source.ts".</summary>
    public string ScopeName { get; set; } = "";

    public string Path { get; set; } = "";
}

/// <summary>A file of snippets in the VS Code format for a language.</summary>
public sealed class SnippetContribution
{
    public string Language { get; set; } = "";

    public string Path { get; set; } = "";
}
