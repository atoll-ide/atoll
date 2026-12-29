using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Atoll.Core.Editing;

namespace Atoll.Core.Languages;

/// <summary>What an enabled plugin contributes, with the folder its relative paths start from.</summary>
public sealed record LanguagePack(string PluginId, string Folder, PluginContributions Contributions);

/// <summary>A language known from a plugin.</summary>
/// <param name="GrammarScope">TextMate scope of its grammar from a plugin, or null (built-in highlighting is used then).</param>
/// <param name="ConfigurationPath">Full path of its language-configuration.json, or null.</param>
public sealed record LanguageInfo(string Id, string Name, string? GrammarScope, string PluginId, string? ConfigurationPath);

/// <summary>A snippet file with its full path.</summary>
public sealed record SnippetFile(string Language, string Path);

/// <summary>
/// Languages from the enabled language plugins: which language a file is in, where its grammar,
/// snippets and language server are. Built again whenever a plugin is turned on or off; immutable.
/// When two plugins claim the same thing (an extension, a grammar scope), the first one wins.
/// Files no plugin claims get a language id from the built-in table (<see cref="LanguageIds"/>).
/// </summary>
public sealed class LanguageRegistry
{
    private readonly Dictionary<string, LanguageInfo> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LanguageInfo> _byFilename = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Extension, LanguageInfo Language)> _byExtension = new();
    private readonly Dictionary<string, string> _grammars = new(StringComparer.Ordinal);
    private readonly List<SnippetFile> _snippets = new();
    private readonly List<ServerDefinition> _servers = new();
    private readonly List<Atoll.Core.Toolchain.ToolDefinition> _tools = new();
    private readonly List<Atoll.Core.Running.RunnerContribution> _runners = new();
    private readonly List<Atoll.Core.Debugging.DebuggerContribution> _debuggers = new();

    public static LanguageRegistry Empty { get; } = new(Array.Empty<LanguagePack>());

    public LanguageRegistry(IEnumerable<LanguagePack> packs)
    {
        var packList = packs.ToList();

        foreach (var pack in packList)
        {
            foreach (var grammar in pack.Contributions.Grammars)
            {
                if (grammar.ScopeName.Length > 0 && grammar.Path.Length > 0)
                {
                    _grammars.TryAdd(grammar.ScopeName, Resolve(pack, grammar.Path));
                }
            }
        }

        foreach (var pack in packList)
        {
            foreach (var language in pack.Contributions.Languages.Where(l => l.Id.Length > 0))
            {
                if (_byId.ContainsKey(language.Id))
                {
                    continue;
                }

                var scope = packList
                    .SelectMany(p => p.Contributions.Grammars)
                    .FirstOrDefault(g => string.Equals(g.Language, language.Id, StringComparison.OrdinalIgnoreCase)
                                         && _grammars.ContainsKey(g.ScopeName))
                    ?.ScopeName;
                var name = language.Aliases.FirstOrDefault(a => a.Length > 0) ?? language.Id;
                var configuration = string.IsNullOrEmpty(language.Configuration) ? null : Resolve(pack, language.Configuration);
                var info = new LanguageInfo(language.Id, name, scope, pack.PluginId, configuration);
                _byId[language.Id] = info;

                foreach (var filename in language.Filenames.Where(f => f.Length > 0))
                {
                    _byFilename.TryAdd(filename, info);
                }

                foreach (var extension in language.Extensions.Where(e => e.Length > 0))
                {
                    if (!_byExtension.Any(e => string.Equals(e.Extension, extension, StringComparison.OrdinalIgnoreCase)))
                    {
                        _byExtension.Add((extension, info));
                    }
                }
            }

            foreach (var snippet in pack.Contributions.Snippets.Where(s => s.Language.Length > 0 && s.Path.Length > 0))
            {
                _snippets.Add(new SnippetFile(snippet.Language, Resolve(pack, snippet.Path)));
            }

            foreach (var server in pack.Contributions.LanguageServers)
            {
                if (server.IsValid && !_servers.Any(s => s.Id == server.Id))
                {
                    if (server.Name.Length == 0)
                    {
                        server.Name = server.Id;
                    }

                    server.PluginId = pack.PluginId;
                    if (server.Npm is { Lock.Length: > 0 } npm)
                    {
                        npm.LockPath = Resolve(pack, npm.Lock);
                    }

                    if (server.Npm is { Script.Length: > 0 } scripted)
                    {
                        scripted.ScriptPath = Resolve(pack, scripted.Script);
                    }

                    _servers.Add(server);
                }
            }

            foreach (var tool in pack.Contributions.Tools)
            {
                if (tool.IsValid && !_tools.Any(t => string.Equals(t.Id, tool.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    if (tool.Name.Length == 0)
                    {
                        tool.Name = tool.Id;
                    }

                    tool.PluginId = pack.PluginId;
                    _tools.Add(tool);
                }
            }

            foreach (var runner in pack.Contributions.Runners)
            {
                if (runner.IsValid && !_runners.Any(r => string.Equals(r.Language, runner.Language, StringComparison.OrdinalIgnoreCase)))
                {
                    runner.PluginId = pack.PluginId;
                    _runners.Add(runner);
                }
            }

            foreach (var debugger in pack.Contributions.Debuggers)
            {
                if (debugger.IsValid && !_debuggers.Any(d => string.Equals(d.Type, debugger.Type, StringComparison.OrdinalIgnoreCase)))
                {
                    debugger.PluginId = pack.PluginId;
                    debugger.PluginFolder = pack.Folder;
                    _debuggers.Add(debugger);
                }
            }
        }

        // ".d.ts" must win over ".ts".
        _byExtension.Sort((a, b) => b.Extension.Length.CompareTo(a.Extension.Length));
    }

    public IReadOnlyCollection<LanguageInfo> Languages => _byId.Values;

    public IReadOnlyList<SnippetFile> Snippets => _snippets;

    public IReadOnlyList<ServerDefinition> Servers => _servers;

    /// <summary>Programs the enabled plugins need; when two plugins declare the same id, the first one wins.</summary>
    public IReadOnlyList<Atoll.Core.Toolchain.ToolDefinition> Tools => _tools;

    /// <summary>Debuggers of the enabled plugins; when two plugins declare the same type, the first one wins.</summary>
    public IReadOnlyList<Atoll.Core.Debugging.DebuggerContribution> Debuggers => _debuggers;

    /// <summary>
    /// The debugger for a language's files, or null: the first that names the language and has what it needs on the
    /// machine (<see cref="Atoll.Core.Debugging.DebuggerContribution.PreferredIf"/>), else the first that names it.
    /// </summary>
    public Atoll.Core.Debugging.DebuggerContribution? DebuggerFor(string languageId, Func<string, bool>? fileExists = null)
    {
        var debuggers = _debuggers.Where(d => d.Debugs(languageId)).ToList();
        return debuggers.Count < 2 ? debuggers.FirstOrDefault()
            : debuggers.FirstOrDefault(d => d.IsPreferred(fileExists ?? File.Exists)) ?? debuggers[0];
    }

    /// <summary>Some debugger stops in files of the language: they get the breakpoint column.</summary>
    public bool TakesBreakpoints(string languageId) => _debuggers.Any(d => d.TakesBreakpoints(languageId));

    /// <summary>The debugger of a launch configuration's "type", or null.</summary>
    public Atoll.Core.Debugging.DebuggerContribution? DebuggerOfType(string type) =>
        _debuggers.FirstOrDefault(d => d.IsOfType(type));

    /// <summary>How each language's files are run; the first plugin that names a language wins.</summary>
    public IReadOnlyList<Atoll.Core.Running.RunnerContribution> Runners => _runners;

    /// <summary>The plugin language of a file (by its whole name first, then by extension), or null.</summary>
    public LanguageInfo? FindByPath(string path)
    {
        var name = Path.GetFileName(path);
        if (_byFilename.TryGetValue(name, out var byName))
        {
            return byName;
        }

        foreach (var (extension, language) in _byExtension)
        {
            if (name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                return language;
            }
        }

        return null;
    }

    public LanguageInfo? FindById(string id) => _byId.GetValueOrDefault(id);

    /// <summary>Language id of a file: from a plugin, else from the built-in table.</summary>
    public string LanguageIdFor(string path) => FindByPath(path)?.Id ?? LanguageIds.FromPath(path);

    /// <summary>Full path of a plugin grammar with this scope, or null.</summary>
    public string? GrammarPath(string scopeName) => _grammars.GetValueOrDefault(scopeName);

    private static string Resolve(LanguagePack pack, string relative) =>
        Path.GetFullPath(Path.Combine(pack.Folder, relative));
}
