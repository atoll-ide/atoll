using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Atoll.Core.Languages;

/// <summary>A pair the editor closes by itself: typing <see cref="Open"/> inserts <see cref="Close"/> after the caret.</summary>
public sealed record AutoClosingPair(string Open, string Close, bool NotInString = false, bool NotInComment = false);

public enum EnterIndent
{
    /// <summary>The new line keeps the indentation.</summary>
    None,

    /// <summary>One level more.</summary>
    Indent,

    /// <summary>One level more for the caret line, and the text after the caret goes to a line with the old indentation: {|}.</summary>
    IndentOutdent,

    /// <summary>One level less.</summary>
    Outdent,
}

/// <summary>
/// What Enter does when the text around the caret matches: e.g. inside a JSDoc comment the new
/// line starts with " * ", after "def f():" in Python it is indented.
/// </summary>
public sealed record OnEnterRule(Regex BeforeText, Regex? AfterText, Regex? PreviousLineText, EnterIndent Indent,
    string? AppendText, int RemoveText);

/// <summary>
/// How typing works in a language: comments, brackets, pairs closed automatically, what Enter does.
/// Read from a VS Code <c>language-configuration.json</c> (JSON with comments). Parts it does not
/// have fall back to VS Code's defaults; <see cref="Default"/> is used for files without one.
/// Patterns are JavaScript regular expressions; the ones .NET cannot compile are skipped.
/// </summary>
public sealed class LanguageConfiguration
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(50);

    /// <summary>VS Code's default for "autoCloseBefore": a pair is closed only before these characters (or the line end).</summary>
    public const string DefaultAutoCloseBefore = ";:.,=}])> \n\t";

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>For files of languages without a configuration: C-like brackets and quotes, no comment tokens.</summary>
    public static LanguageConfiguration Default { get; } = new()
    {
        Brackets = new[] { ("{", "}"), ("[", "]"), ("(", ")") },
        AutoClosingPairs = new[]
        {
            new AutoClosingPair("{", "}"), new AutoClosingPair("[", "]"), new AutoClosingPair("(", ")"),
            new AutoClosingPair("\"", "\""), new AutoClosingPair("'", "'"), new AutoClosingPair("`", "`"),
        },
        SurroundingPairs = new[] { ("{", "}"), ("[", "]"), ("(", ")"), ("\"", "\""), ("'", "'"), ("`", "`") },
        AutoCloseBefore = ";:,)]}",
    };

    public string? LineComment { get; private init; }

    public (string Open, string Close)? BlockComment { get; private init; }

    /// <summary>Brackets that change indentation: Enter after an opening one indents, typing a closing one on an empty line outdents.</summary>
    public IReadOnlyList<(string Open, string Close)> Brackets { get; private init; } = Array.Empty<(string, string)>();

    public IReadOnlyList<AutoClosingPair> AutoClosingPairs { get; private init; } = Array.Empty<AutoClosingPair>();

    /// <summary>Typing the opening one with text selected puts the pair around the selection.</summary>
    public IReadOnlyList<(string Open, string Close)> SurroundingPairs { get; private init; } = Array.Empty<(string, string)>();

    public string AutoCloseBefore { get; private init; } = DefaultAutoCloseBefore;

    public IReadOnlyList<OnEnterRule> OnEnterRules { get; private init; } = Array.Empty<OnEnterRule>();

    /// <summary>A line matching it makes the next one indented (when no Enter rule matched).</summary>
    public Regex? IncreaseIndentPattern { get; private init; }

    public static LanguageConfiguration Load(string path) => Parse(File.ReadAllText(path));

    public static LanguageConfiguration Parse(string json)
    {
        using var document = JsonDocument.Parse(json, JsonOptions);
        var root = document.RootElement;

        string? lineComment = null;
        (string, string)? blockComment = null;
        if (root.TryGetProperty("comments", out var comments) && comments.ValueKind == JsonValueKind.Object)
        {
            if (comments.TryGetProperty("lineComment", out var line) && line.ValueKind == JsonValueKind.String
                                                                     && line.GetString() is { Length: > 0 } token)
            {
                lineComment = token;
            }

            if (comments.TryGetProperty("blockComment", out var block) && ReadPair(block) is { } pair)
            {
                blockComment = pair;
            }
        }

        var brackets = ReadPairs(root, "brackets");

        // As in VS Code: no autoClosingPairs means the brackets are closed; no surroundingPairs means the closing pairs surround.
        var autoClosing = new List<AutoClosingPair>();
        if (root.TryGetProperty("autoClosingPairs", out var pairs) && pairs.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in pairs.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Array && ReadPair(item) is { } simple)
                {
                    autoClosing.Add(new AutoClosingPair(simple.Open, simple.Close));
                }
                else if (item.ValueKind == JsonValueKind.Object
                         && item.TryGetProperty("open", out var open) && open.GetString() is { Length: > 0 } openText
                         && item.TryGetProperty("close", out var close) && close.GetString() is { Length: > 0 } closeText)
                {
                    var notIn = item.TryGetProperty("notIn", out var n) && n.ValueKind == JsonValueKind.Array
                        ? n.EnumerateArray().Select(e => e.GetString()).ToList()
                        : new List<string?>();
                    autoClosing.Add(new AutoClosingPair(openText, closeText, notIn.Contains("string"), notIn.Contains("comment")));
                }
            }
        }
        else
        {
            autoClosing.AddRange(brackets.Select(b => new AutoClosingPair(b.Open, b.Close)));
        }

        var surrounding = root.TryGetProperty("surroundingPairs", out _)
            ? ReadPairs(root, "surroundingPairs")
            : autoClosing.Select(p => (p.Open, p.Close)).ToList();

        var autoCloseBefore = root.TryGetProperty("autoCloseBefore", out var before) && before.ValueKind == JsonValueKind.String
            ? before.GetString() ?? DefaultAutoCloseBefore
            : DefaultAutoCloseBefore;

        Regex? increaseIndent = null;
        if (root.TryGetProperty("indentationRules", out var indentation) && indentation.ValueKind == JsonValueKind.Object
                                                                         && indentation.TryGetProperty("increaseIndentPattern", out var increase))
        {
            increaseIndent = ReadRegex(increase);
        }

        return new LanguageConfiguration
        {
            LineComment = lineComment,
            BlockComment = blockComment,
            Brackets = brackets,
            AutoClosingPairs = autoClosing,
            SurroundingPairs = surrounding,
            AutoCloseBefore = autoCloseBefore,
            OnEnterRules = ReadEnterRules(root),
            IncreaseIndentPattern = increaseIndent,
        };
    }

    /// <summary>True when the regex matches; a pattern that runs too long counts as no match.</summary>
    public static bool Matches(Regex regex, string text)
    {
        try
        {
            return regex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static List<OnEnterRule> ReadEnterRules(JsonElement root)
    {
        var rules = new List<OnEnterRule>();
        if (!root.TryGetProperty("onEnterRules", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return rules;
        }

        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("beforeText", out var beforeElement) || ReadRegex(beforeElement) is not { } beforeText
                || !item.TryGetProperty("action", out var action) || action.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            // A rule with a condition we cannot compile would fire too often: skip the whole rule.
            Regex? afterText = null;
            if (item.TryGetProperty("afterText", out var afterElement) && (afterText = ReadRegex(afterElement)) is null)
            {
                continue;
            }

            Regex? previousLine = null;
            if (item.TryGetProperty("previousLineText", out var previousElement) && (previousLine = ReadRegex(previousElement)) is null)
            {
                continue;
            }

            var indent = action.TryGetProperty("indent", out var i) ? i.GetString() switch
            {
                "indent" => EnterIndent.Indent,
                "indentOutdent" => EnterIndent.IndentOutdent,
                "outdent" => EnterIndent.Outdent,
                _ => EnterIndent.None,
            } : EnterIndent.None;
            var appendText = action.TryGetProperty("appendText", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
            var removeText = action.TryGetProperty("removeText", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt32() : 0;

            rules.Add(new OnEnterRule(beforeText, afterText, previousLine, indent, appendText, removeText));
        }

        return rules;
    }

    /// <summary>A pattern is a string or { "pattern": "...", "flags": "i" }.</summary>
    private static Regex? ReadRegex(JsonElement element)
    {
        string? pattern;
        var options = RegexOptions.None;
        if (element.ValueKind == JsonValueKind.String)
        {
            pattern = element.GetString();
        }
        else if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("pattern", out var p))
        {
            pattern = p.GetString();
            if (element.TryGetProperty("flags", out var flags) && flags.GetString() is { } f && f.Contains('i'))
            {
                options |= RegexOptions.IgnoreCase;
            }
        }
        else
        {
            return null;
        }

        if (pattern is null)
        {
            return null;
        }

        try
        {
            return new Regex(pattern, options, RegexTimeout);
        }
        catch (ArgumentException)
        {
            // JavaScript reads [\w-.] as "word character, '-' or '.'"; .NET wants the '-' escaped.
            // Outside a class "\w-" and "\w\-" mean the same, so escaping everywhere is safe.
            var fixedPattern = Regex.Replace(pattern, @"(?<!\\)(\\[wdsWDS])-", @"$1\-");
            try
            {
                return fixedPattern == pattern ? null : new Regex(fixedPattern, options, RegexTimeout);
            }
            catch (ArgumentException)
            {
                return null; // other JavaScript-only syntax
            }
        }
    }

    private static List<(string Open, string Close)> ReadPairs(JsonElement root, string name)
    {
        var list = new List<(string, string)>();
        if (root.TryGetProperty(name, out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (ReadPair(item) is { } pair)
                {
                    list.Add(pair);
                }
            }
        }

        return list;
    }

    /// <summary>["(", ")"] or { "open": "(", "close": ")" }.</summary>
    private static (string Open, string Close)? ReadPair(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var o = element.TryGetProperty("open", out var oe) && oe.ValueKind == JsonValueKind.String ? oe.GetString() : null;
            var c = element.TryGetProperty("close", out var ce) && ce.ValueKind == JsonValueKind.String ? ce.GetString() : null;
            return o is { Length: > 0 } && c is { Length: > 0 } ? (o, c) : null;
        }

        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() != 2)
        {
            return null;
        }

        var open = element[0].ValueKind == JsonValueKind.String ? element[0].GetString() : null;
        var close = element[1].ValueKind == JsonValueKind.String ? element[1].GetString() : null;
        return open is { Length: > 0 } && close is { Length: > 0 } ? (open, close) : null;
    }
}

/// <summary>
/// Language configurations of the enabled language plugins, read on first use and kept.
/// Languages without one get <see cref="LanguageConfiguration.Default"/>.
/// </summary>
public sealed class LanguageConfigurations
{
    private readonly LanguageRegistry _registry;
    private readonly Dictionary<string, LanguageConfiguration> _cache = new(StringComparer.OrdinalIgnoreCase);

    public LanguageConfigurations(LanguageRegistry registry)
    {
        _registry = registry;
    }

    public LanguageConfiguration For(string languageId)
    {
        if (_cache.TryGetValue(languageId, out var cached))
        {
            return cached;
        }

        var configuration = LanguageConfiguration.Default;
        if (_registry.FindById(languageId)?.ConfigurationPath is { } path)
        {
            try
            {
                configuration = LanguageConfiguration.Load(path);
            }
            catch (Exception)
            {
                // A broken file: typing works as for an unknown language.
            }
        }

        _cache[languageId] = configuration;
        return configuration;
    }
}
