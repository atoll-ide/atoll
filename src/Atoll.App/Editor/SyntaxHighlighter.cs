using System;
using Atoll.Core.Settings;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using Atoll.App.Theme;
using Atoll.Core.Languages;
using Atoll.Sdk;
using TextMateSharp.Grammars;
using TextMateSharp.Internal.Grammars.Reader;
using TextMateSharp.Internal.Themes.Reader;
using TextMateSharp.Internal.Types;
using TextMateSharp.Registry;
using TextMateSharp.Themes;
using Atoll.Core.Localization;
using TextMateInstall = AvaloniaEdit.TextMate.TextMate;

namespace Atoll.App.Editor;

/// <summary>
/// Syntax highlighting with TextMate grammars (the same format as VS Code).
/// Colors come from the six syntax colors of our theme, turned into a VS Code-style theme on the fly.
/// Grammars of the enabled language plugins come first; the grammars built into TextMateSharp are
/// the basic highlighting for everything else (and for scopes a plugin grammar includes).
/// The grammar registry is created lazily on the first highlighted file to keep startup fast.
/// </summary>
public sealed class SyntaxHighlighter
{
    private static string PlainText => L.T("language.plainText", "Plain Text");

    private readonly TextEditor _editor;
    private RegistryOptions? _options;
    private LanguageRegistry _languages = LanguageRegistry.Empty;
    private TextMateInstall.Installation? _installation;
    private ThemeColors? _colors;

    public SyntaxHighlighter(TextEditor editor)
    {
        _editor = editor;
        _semantics = new SemanticColorizer(editor.TextArea.TextView, StyleOf);
    }

    private readonly SemanticColorizer _semantics;

    /// <summary>The names of this document are colored as the language server says; null: only the grammar's colors.</summary>
    public void ShowSemantics(EditorDocument? document, bool names) => _semantics.Show(document, names && _colors?.SemanticHighlighting != false);

    /// <summary>
    /// Raised after TextMate applied a theme. TextMate may change editor brushes
    /// (background, selection, line numbers), so the window puts ours back.
    /// </summary>
    public event Action? ThemeApplied;

    /// <summary>Raised when a grammar fails; may be called from a background thread, is re-posted to the UI thread.</summary>
    public event Action<Exception>? Error;

    private RegistryOptions Options => _options ??= new RegistryOptions(ThemeName.DarkPlus);

    // ---------- Code snippets (hovers, parameter hints) ----------

    private static readonly Dictionary<string, string> FenceLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ts"] = "typescript", ["tsx"] = "typescriptreact", ["js"] = "javascript", ["jsx"] = "javascriptreact",
        ["py"] = "python", ["python3"] = "python", ["cs"] = "csharp", ["c#"] = "csharp", ["sh"] = "shellscript",
        ["bash"] = "shellscript", ["shell"] = "shellscript", ["yml"] = "yaml", ["ps1"] = "powershell", ["c++"] = "cpp",
        ["htm"] = "html", ["md"] = "markdown", ["rs"] = "rust", ["golang"] = "go",
    };

    private Registry? _codeRegistry;
    private readonly Dictionary<string, IGrammar?> _codeGrammars = new(StringComparer.Ordinal);

    /// <summary>
    /// Colors a code snippet (a code block of a hover, a signature) with the editor's grammars and theme:
    /// one list of runs per line, each run with its color ("#RRGGBB") and style. Null when the language
    /// is unknown or the theme is not set yet; then the snippet is shown in one color.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<CodeRun>>? Colorize(string code, string? language)
    {
        if (_colors is null || string.IsNullOrWhiteSpace(language) || code.Length > 20_000)
        {
            return null;
        }

        try
        {
            var registry = _codeRegistry;
            if (registry is null)
            {
                registry = new Registry(new PluginGrammars(Options, _languages));
                registry.SetTheme(BuildTheme(_colors));
                _codeRegistry = registry;
                _codeGrammars.Clear();
            }

            var id = FenceLanguages.GetValueOrDefault(language.Trim(), language.Trim().ToLowerInvariant());
            if (!_codeGrammars.TryGetValue(id, out var grammar))
            {
                var scope = _languages.FindById(id)?.GrammarScope ?? BuiltInScope(() => Options.GetScopeByLanguageId(id))
                            ?? BuiltInScope(() => Options.GetScopeByExtension("." + id));
                grammar = scope is null ? null : registry.LoadGrammar(scope);
                _codeGrammars[id] = grammar;
            }

            if (grammar is null)
            {
                return null;
            }

            var theme = registry.GetTheme();
            var lines = new List<IReadOnlyList<CodeRun>>();
            IStateStack? state = null;
            foreach (var line in code.Replace("\r\n", "\n").Split('\n'))
            {
                var result = grammar.TokenizeLine(new LineText(line), state, TimeSpan.FromMilliseconds(50));
                state = result.RuleStack;
                var runs = new List<CodeRun>();
                foreach (var token in result.Tokens)
                {
                    var start = Math.Min(token.StartIndex, line.Length);
                    var end = Math.Min(token.EndIndex, line.Length);
                    if (end <= start)
                    {
                        continue;
                    }

                    // As AvaloniaEdit.TextMate does it: the first rule with a value wins.
                    var foreground = -1;
                    var fontStyle = -1;
                    foreach (var rule in theme.Match(token.Scopes))
                    {
                        if (foreground == -1 && rule.foreground > 0)
                        {
                            foreground = rule.foreground;
                        }

                        if (fontStyle == -1 && (int)rule.fontStyle > 0)
                        {
                            fontStyle = (int)rule.fontStyle;
                        }
                    }

                    var style = fontStyle > 0 ? (TextMateSharp.Themes.FontStyle)fontStyle : TextMateSharp.Themes.FontStyle.None;
                    runs.Add(new CodeRun(line[start..end], foreground > 0 ? theme.GetColor(foreground) : null,
                        style.HasFlag(TextMateSharp.Themes.FontStyle.Bold), style.HasFlag(TextMateSharp.Themes.FontStyle.Italic)));
                }

                if (runs.Count == 0 && line.Length > 0)
                {
                    runs.Add(new CodeRun(line, null, false, false));
                }

                lines.Add(runs);
            }

            return lines;
        }
        catch (Exception)
        {
            return null; // a grammar that cannot handle the snippet: plain text is fine
        }
    }

    /// <summary>
    /// The languages of the enabled plugins changed. Compiled grammars are cached inside the TextMate
    /// installation, so it is dropped; the caller applies the grammar of the current tab again.
    /// </summary>
    public void SetLanguages(LanguageRegistry languages)
    {
        _languages = languages;
        _codeRegistry = null;
        Uninstall();
    }

    /// <summary>Finds the grammar scope (e.g. "source.ts") and a readable language name for a file.</summary>
    public (string? Scope, string Language) Detect(string path)
    {
        if (_languages.FindByPath(path) is { } pluginLanguage)
        {
            // A plugin language without its own grammar still gets the basic highlighting.
            var scope = pluginLanguage.GrammarScope ?? BuiltInScope(() => Options.GetScopeByLanguageId(pluginLanguage.Id))
                                              ?? BuiltInScope(() => Options.GetScopeByExtension(Path.GetExtension(path)));
            return (scope, pluginLanguage.Name);
        }

        var extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension))
        {
            return (null, PlainText);
        }

        try
        {
            var scope = Options.GetScopeByExtension(extension);
            var language = Options.GetLanguageByExtension(extension);
            var name = language?.Aliases?.FirstOrDefault() ?? language?.Id ?? PlainText;
            return (scope, scope is null ? PlainText : name);
        }
        catch (Exception)
        {
            return (null, PlainText);
        }
    }

    private static string? BuiltInScope(Func<string?> find)
    {
        try
        {
            var scope = find();
            return string.IsNullOrEmpty(scope) ? null : scope;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Highlights the editor's current document with the given grammar, or turns highlighting
    /// off when scope is null (plain text and very large files). Call after setting Editor.Document.
    /// </summary>
    public void Apply(string? scope)
    {
        if (scope is null)
        {
            Uninstall();
            return;
        }

        try
        {
            EnsureInstalled();
            _installation!.SetGrammar(scope);
        }
        catch (Exception ex)
        {
            Uninstall();
            Error?.Invoke(ex);
        }
    }

    private readonly Dictionary<string, Avalonia.Media.Color?> _scopeColors = new(StringComparer.Ordinal);

    /// <summary>
    /// The colors of a line for the minimap: where each token starts (column) and its theme color (null: the text
    /// color). False when the file is not highlighted or the line is not tokenized yet. Colors are remembered per
    /// scope list, so scrolling does not match the theme again.
    /// </summary>
    public bool LineColors(int lineIndex, List<(int Start, Avalonia.Media.Color? Color)> into)
    {
        into.Clear();
        try
        {
            if (_colors is null || _installation?.EditorModel is not { } model || model.Get(lineIndex)?.Tokens is not { Count: > 0 } tokens)
            {
                return false;
            }

            var theme = ThemeOf(_colors);
            foreach (var token in tokens)
            {
                var key = string.Join('|', token.Scopes);
                if (!_scopeColors.TryGetValue(key, out var color))
                {
                    color = null;
                    foreach (var rule in theme.Match(token.Scopes))
                    {
                        if (rule.foreground > 0)
                        {
                            color = Avalonia.Media.Color.TryParse(theme.GetColor(rule.foreground), out var parsed) ? parsed : null;
                            break;
                        }
                    }

                    _scopeColors[key] = color;
                }

                into.Add((token.StartIndex, color));
            }

            return true;
        }
        catch (Exception)
        {
            into.Clear();
            return false; // the model changes under us while typing: plain blocks this time
        }
    }

    /// <summary>The theme, to match scopes with outside of the installed grammar.</summary>
    private TextMateSharp.Themes.Theme ThemeOf(ThemeColors colors)
    {
        if (_codeRegistry is null)
        {
            _codeRegistry = new Registry(new PluginGrammars(Options, _languages));
            _codeRegistry.SetTheme(BuildTheme(colors));
            _codeGrammars.Clear();
            _scopeColors.Clear();
        }

        return _codeRegistry.GetTheme();
    }

    /// <summary>
    /// How the theme shows a kind of name: its own semantic rules first, then the scopes VS Code uses for the kind.
    /// Without a color for it the grammar's color stays.
    /// </summary>
    private SemanticStyle StyleOf(SemanticKind kind, string? language)
    {
        if (_colors is null)
        {
            return default;
        }

        var (foreground, fontStyle) = _colors.SemanticColors is { } rules ? SemanticRules.Find(rules, kind, language) : (null, null);
        if (foreground is null)
        {
            try
            {
                var theme = ThemeOf(_colors);
                foreach (var scope in kind.Scopes)
                {
                    if (theme.Match([scope]).FirstOrDefault(r => r.foreground > 0) is { } rule)
                    {
                        foreground = theme.GetColor(rule.foreground);
                        break;
                    }
                }
            }
            catch (Exception)
            {
                return default;
            }
        }

        return new SemanticStyle(
            Avalonia.Media.Color.TryParse(foreground, out var color) ? new Avalonia.Media.Immutable.ImmutableSolidColorBrush(color) : null,
            fontStyle?.Contains("bold", StringComparison.Ordinal), fontStyle?.Contains("italic", StringComparison.Ordinal));
    }

    /// <summary>
    /// TextMate scopes of the character before <paramref name="offset"/> (outermost first), or
    /// empty when the file is not highlighted or its line is not tokenized yet.
    /// </summary>
    public IReadOnlyList<string> ScopesAt(int offset)
    {
        try
        {
            if (_installation?.EditorModel is not { } model || _editor.Document is not { } document)
            {
                return Array.Empty<string>();
            }

            var line = document.GetLineByOffset(offset);
            var column = Math.Max(0, offset - line.Offset - 1);
            var tokens = model.Get(line.LineNumber - 1)?.Tokens;
            if (tokens is null || tokens.Count == 0)
            {
                return Array.Empty<string>();
            }

            var token = tokens[0];
            foreach (var candidate in tokens)
            {
                if (candidate.StartIndex > column)
                {
                    break;
                }

                token = candidate;
            }

            return token.Scopes;
        }
        catch (Exception)
        {
            return Array.Empty<string>(); // the model changes under us while typing: no context this time
        }
    }

    /// <summary>Remembers the theme colors and re-colors the current document.</summary>
    public void SetTheme(ThemeColors colors)
    {
        _colors = colors.Clone();
        _codeRegistry = null; // snippets in hovers get the new colors too
        _semantics.ForgetStyles();
        if (_installation is null)
        {
            return;
        }

        try
        {
            _installation.SetTheme(BuildTheme(_colors));
        }
        catch (Exception ex)
        {
            Error?.Invoke(ex);
        }
    }

    private void EnsureInstalled()
    {
        if (_installation is not null)
        {
            return;
        }

        _installation = TextMateInstall.InstallTextMate(_editor, new PluginGrammars(Options, _languages), true, OnTextMateError);
        _semantics.ToTheEnd(); // after TextMate: over its colors
        _installation.AppliedTheme += (_, _) => ThemeApplied?.Invoke();

        if (_colors is not null)
        {
            _installation.SetTheme(BuildTheme(_colors));
        }
    }

    private void Uninstall()
    {
        if (_installation is null)
        {
            return;
        }

        _installation.Dispose();
        _installation = null;
        ThemeApplied?.Invoke();
    }

    private void OnTextMateError(Exception ex)
    {
        Dispatcher.UIThread.Post(() => Error?.Invoke(ex));
    }

    // ---------- Theme ----------

    /// <summary>
    /// Builds a VS Code-format theme. An imported VS Code theme brings all its rules (the code looks as
    /// there); our own themes get rules built from the group colors. Only token colors are set: editor
    /// background, selection and line numbers stay under our control. More specific scopes win, so e.g.
    /// "keyword.operator" overrides "keyword".
    /// </summary>
    private static IRawTheme BuildTheme(ThemeColors c)
    {
        var text = ColorHex.ToHex(c.Text);
        var rules = new List<object> { Rule(null, text) };
        if (c.TokenColors is { } imported)
        {
            foreach (var rule in imported)
            {
                rules.Add(Rule(new[] { rule.Scope }, rule.Foreground, rule.FontStyle));
            }
        }
        else
        {
            AddOwnRules(rules, c, text);
        }

        var theme = new Dictionary<string, object>
        {
            ["name"] = string.IsNullOrEmpty(c.Name) ? "IDE" : c.Name,
            ["type"] = IsDark(c) ? "dark" : "light",
            ["tokenColors"] = rules,
        };

        var json = JsonSerializer.Serialize(theme);
        using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        return ThemeReader.ReadThemeSync(reader);
    }

    private static bool IsDark(ThemeColors c) => Oklch.FromColor(c.Background).L < 0.6;

    private static void AddOwnRules(List<object> rules, ThemeColors c, string text)
    {
        var isDark = IsDark(c);
        string Hex(SyntaxGroup group) => ColorHex.ToHex(c.Syntax(group));
        var keyword = Hex(SyntaxGroup.Keyword);
        var function = Hex(SyntaxGroup.Function);

        rules.AddRange(new[]
        {
            Rule(new[] { "comment", "punctuation.definition.comment" }, Hex(SyntaxGroup.Comment), "italic"),
            Rule(new[] { "string", "punctuation.definition.string", "string.template", "string.regexp",
                         "markup.inline.raw", "markup.fenced_code", "entity.other.attribute-value" }, Hex(SyntaxGroup.String)),
            Rule(new[] { "constant.numeric", "constant.language", "constant.character", "constant.other",
                         "support.constant", "variable.other.enummember" }, Hex(SyntaxGroup.Number)),
            Rule(new[] { "keyword", "storage", "storage.type", "storage.modifier", "variable.language",
                         "keyword.control", "support.type.property-name.css",
                         "meta.preprocessor", "keyword.other.directive" }, keyword),
            Rule(new[] { "entity.name.function", "support.function", "meta.function-call.generic",
                         "entity.name.method", "variable.function" }, function),
            Rule(new[] { "entity.name.type", "entity.name.class", "entity.name.interface", "entity.name.struct",
                         "entity.name.enum", "entity.name.namespace", "support.type", "support.class",
                         "entity.other.inherited-class", "storage.type.primitive", "keyword.type" }, Hex(SyntaxGroup.Type)),
            Rule(new[] { "entity.name.tag", "punctuation.definition.tag" }, Hex(SyntaxGroup.Tag)),
            Rule(new[] { "entity.other.attribute-name" }, Hex(SyntaxGroup.Attribute)),
            // Operators and punctuation look like normal text, as in most themes.
            Rule(new[] { "keyword.operator", "punctuation", "meta.brace" }, text),
            Rule(new[] { "variable", "variable.other" }, Hex(SyntaxGroup.Variable)),
            Rule(new[] { "variable.other.property", "variable.other.object.property", "variable.other.member",
                         "variable.other.constant.property", "variable.other.event", "support.variable.property",
                         "support.type.property-name", "meta.object-literal.key" }, Hex(SyntaxGroup.Property)),
            Rule(new[] { "variable.parameter" }, Hex(SyntaxGroup.Parameter)),
            Rule(new[] { "keyword.operator.new", "keyword.operator.expression", "keyword.operator.logical.python",
                         "keyword.operator.word" }, keyword),
            Rule(new[] { "markup.heading", "markup.bold" }, keyword, "bold"),
            Rule(new[] { "markup.italic" }, text, "italic"),
            Rule(new[] { "markup.underline.link" }, function),
            // Differences: the colors of the marks in the margin (MainWindow.Gutter.cs).
            Rule(new[] { "markup.inserted", "punctuation.definition.inserted" }, isDark ? "#73C991" : "#2E8B57"),
            Rule(new[] { "markup.deleted", "punctuation.definition.deleted" }, isDark ? "#F48771" : "#C72E2E"),
            Rule(new[] { "meta.diff.header", "meta.diff.index" }, Hex(SyntaxGroup.Comment)),
            Rule(new[] { "meta.diff.range", "punctuation.definition.range.diff" }, function),
            Rule(new[] { "invalid", "invalid.illegal" }, "#F14C4C"),
        });
    }

    private static object Rule(string[]? scope, string? foreground, string? fontStyle = null)
    {
        var settings = new Dictionary<string, string>();
        if (foreground is not null)
        {
            settings["foreground"] = foreground;
        }

        if (fontStyle is not null)
        {
            settings["fontStyle"] = fontStyle;
        }

        return scope is null
            ? new Dictionary<string, object> { ["settings"] = settings }
            : new Dictionary<string, object> { ["scope"] = scope, ["settings"] = settings };
    }

    /// <summary>Grammars from the language plugins first, then the built-in ones.</summary>
    private sealed class PluginGrammars : IRegistryOptions
    {
        private readonly RegistryOptions _builtIn;
        private readonly LanguageRegistry _languages;

        public PluginGrammars(RegistryOptions builtIn, LanguageRegistry languages)
        {
            _builtIn = builtIn;
            _languages = languages;
        }

        public IRawGrammar GetGrammar(string scopeName)
        {
            if (_languages.GrammarPath(scopeName) is { } path && File.Exists(path))
            {
                using var reader = new StreamReader(path);
                return GrammarReader.ReadGrammarSync(reader);
            }

            return _builtIn.GetGrammar(scopeName);
        }

        public ICollection<string> GetInjections(string scopeName) => _builtIn.GetInjections(scopeName);

        public IRawTheme GetTheme(string scopeName) => _builtIn.GetTheme(scopeName);

        public IRawTheme GetDefaultTheme() => _builtIn.GetDefaultTheme();
    }
}
