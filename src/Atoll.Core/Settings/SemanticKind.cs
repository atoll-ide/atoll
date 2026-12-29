using System;
using System.Collections.Generic;
using System.Linq;

namespace Atoll.Core.Settings;

/// <summary>
/// What a language server says a name is ("parameter", "class" + "static"): one object per kind, so what is found for
/// it in a theme can be remembered. Only names: keywords, strings, comments and punctuation are colored by the grammar,
/// which knows more about them (escapes in a string, the parts of a comment).
/// </summary>
public sealed class SemanticKind
{
    private static readonly Dictionary<string, SemanticKind> Known = new(StringComparer.Ordinal);

    // The names of the servers' own types for the standard ones.
    private static readonly Dictionary<string, (string Type, string? Modifier)> Types = new(StringComparer.Ordinal)
    {
        ["namespace"] = ("namespace", null), ["module"] = ("namespace", null),
        ["type"] = ("type", null), ["concept"] = ("type", null), ["delegate"] = ("type", null),
        ["class"] = ("class", null), ["recordClass"] = ("class", null),
        ["struct"] = ("struct", null), ["recordStruct"] = ("struct", null),
        ["interface"] = ("interface", null), ["enum"] = ("enum", null), ["typeParameter"] = ("typeParameter", null),
        ["parameter"] = ("parameter", null), ["variable"] = ("variable", null), ["constant"] = ("variable", "readonly"),
        ["property"] = ("property", null), ["field"] = ("property", null), ["event"] = ("event", null),
        ["enumMember"] = ("enumMember", null), ["function"] = ("function", null),
        ["method"] = ("method", null), ["member"] = ("method", null), ["extensionMethod"] = ("method", null),
        ["macro"] = ("macro", null), ["decorator"] = ("decorator", null),
    };

    private SemanticKind(string type, IReadOnlyList<string> modifiers)
    {
        Type = type;
        Modifiers = modifiers;
    }

    /// <summary>A standard token type of LSP.</summary>
    public string Type { get; }

    public IReadOnlyList<string> Modifiers { get; }

    /// <summary>Whether tokens of this type are names, see <see cref="Of"/>.</summary>
    public static bool IsName(string type) => Types.ContainsKey(type);

    /// <summary>The kind for a token of a server; null when the grammar's color is the better one.</summary>
    public static SemanticKind? Of(string type, IReadOnlyList<string> modifiers)
    {
        // "auto" of C++ is a type for clangd; it reads as the keyword it is.
        if (!Types.TryGetValue(type, out var known) || modifiers.Contains("deduced"))
        {
            return null;
        }

        var all = known.Modifier is { } own ? modifiers.Append(own) : modifiers;
        var sorted = all.Distinct().Order(StringComparer.Ordinal).ToArray();
        var key = known.Type + "." + string.Join('.', sorted);
        lock (Known)
        {
            return Known.TryGetValue(key, out var kind) ? kind : Known[key] = new SemanticKind(known.Type, sorted);
        }
    }

    /// <summary>The TextMate scopes that show this kind, the best first: the ones VS Code uses, so themes made for it fit.</summary>
    public IReadOnlyList<string> Scopes
    {
        get
        {
            var library = Modifiers.Contains("defaultLibrary");
            var constant = Modifiers.Contains("readonly");
            return Type switch
            {
                "namespace" => ["entity.name.namespace"],
                "type" => library ? ["support.type"] : ["entity.name.type", "support.type"],
                "struct" => library ? ["support.class", "entity.name.type"] : ["entity.name.type.struct"],
                "class" => library ? ["support.class", "entity.name.type.class"] : ["entity.name.type.class", "support.class"],
                "interface" => library ? ["support.class", "entity.name.type.interface"] : ["entity.name.type.interface"],
                "enum" => ["entity.name.type.enum"],
                "typeParameter" => ["entity.name.type.parameter"],
                "function" => library ? ["support.function"] : ["entity.name.function", "support.function"],
                "method" => library ? ["support.function"] : ["entity.name.function.member", "support.function"],
                "macro" => ["entity.name.function.preprocessor"],
                "decorator" => ["entity.name.decorator", "entity.name.function"],
                "parameter" => ["variable.parameter"],
                "property" => library ? ["support.variable.property"]
                    : constant ? ["variable.other.constant.property"] : ["variable.other.property"],
                "event" => ["variable.other.event"],
                "enumMember" => ["variable.other.enummember"],
                _ => library ? constant ? ["support.constant"] : ["support.variable"]
                    : constant ? ["variable.other.constant"] : ["variable.other.readwrite", "entity.name.variable"],
            };
        }
    }

    /// <summary>The group of colors a semantic token type belongs to in the settings, or null.</summary>
    public static SyntaxGroup? GroupOf(string type) => type switch
    {
        "namespace" or "type" or "class" or "struct" or "interface" or "enum" or "typeParameter" => SyntaxGroup.Type,
        "function" or "method" or "member" or "macro" or "decorator" => SyntaxGroup.Function,
        "parameter" => SyntaxGroup.Parameter,
        "property" or "event" => SyntaxGroup.Property,
        "variable" => SyntaxGroup.Variable,
        "enumMember" or "number" => SyntaxGroup.Number,
        "keyword" => SyntaxGroup.Keyword,
        "string" => SyntaxGroup.String,
        "comment" => SyntaxGroup.Comment,
        _ => null,
    };
}

/// <summary>The rules of <c>semanticTokenColors</c> of a VS Code theme: <c>type.modifier:language</c>, "*" is any type.</summary>
public static class SemanticRules
{
    /// <summary>The color and the style the rules give a kind; each comes from the most specific rule that has it.</summary>
    public static (string? Foreground, string? FontStyle) Find(IReadOnlyList<TokenRule> rules, SemanticKind kind, string? language)
    {
        string? color = null, style = null;
        int colorScore = -1, styleScore = -1;
        foreach (var rule in rules)
        {
            var score = Score(rule.Scope, kind, language);
            if (rule.Foreground is not null && score >= 0 && score >= colorScore)
            {
                (color, colorScore) = (rule.Foreground, score);
            }

            if (rule.FontStyle is not null && score >= 0 && score >= styleScore)
            {
                (style, styleScore) = (rule.FontStyle, score);
            }
        }

        return (color, style);
    }

    /// <summary>As in VS Code: a named type and every modifier count 100, the language 10; -1 when the rule is for something else.</summary>
    private static int Score(string selector, SemanticKind kind, string? language)
    {
        var score = 0;
        var colon = selector.IndexOf(':');
        if (colon >= 0)
        {
            if (!string.Equals(selector[(colon + 1)..].Trim(), language, StringComparison.Ordinal))
            {
                return -1;
            }

            score += 10;
            selector = selector[..colon];
        }

        var parts = selector.Trim().Split('.');
        if (parts[0] != "*")
        {
            if (parts[0] != kind.Type && !(parts[0] == "member" && kind.Type == "method"))
            {
                return -1;
            }

            score += 100;
        }

        foreach (var modifier in parts.Skip(1))
        {
            if (!kind.Modifiers.Contains(modifier))
            {
                return -1;
            }

            score += 100;
        }

        return score;
    }

    /// <summary>Every rule of a group with the new color, see <see cref="TokenRules.Recolor"/>.</summary>
    public static List<TokenRule> Recolor(IReadOnlyList<TokenRule> rules, SyntaxGroup group, string color) =>
        rules.Select(r => r.Foreground is not null && SemanticKind.GroupOf(r.Scope.Split('.', ':')[0].Trim()) == group
            ? r with { Foreground = color } : r).ToList();
}
