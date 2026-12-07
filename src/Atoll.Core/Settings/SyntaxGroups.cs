using System;
using System.Collections.Generic;
using System.Linq;
using Atoll.Core.Localization;

namespace Atoll.Core.Settings;

/// <summary>The colors of code a theme lets the user set. A VS Code theme has hundreds of rules; each falls into one group (or none).</summary>
public enum SyntaxGroup
{
    Keyword,
    String,
    Comment,
    Function,
    Type,
    Number,
    Variable,
    Property,
    Parameter,
    Tag,
    Attribute,
}

/// <summary>One rule of a TextMate theme: a single scope selector and how it looks.</summary>
public sealed record TokenRule(string Scope, string? Foreground, string? FontStyle = null);

/// <summary>Which group a TextMate scope belongs to, and the scopes a group stands for.</summary>
public static class SyntaxGroups
{
    public static readonly IReadOnlyList<SyntaxGroup> All = Enum.GetValues<SyntaxGroup>();

    public static string Title(SyntaxGroup group) => group switch
    {
        SyntaxGroup.Keyword => L.T("syntax.keyword", "Keywords"),
        SyntaxGroup.String => L.T("syntax.string", "Strings"),
        SyntaxGroup.Comment => L.T("syntax.comment", "Comments"),
        SyntaxGroup.Function => L.T("syntax.function", "Functions"),
        SyntaxGroup.Type => L.T("syntax.type", "Types"),
        SyntaxGroup.Number => L.T("syntax.number", "Numbers and constants"),
        SyntaxGroup.Variable => L.T("syntax.variable", "Variables"),
        SyntaxGroup.Property => L.T("syntax.property", "Properties"),
        SyntaxGroup.Parameter => L.T("syntax.parameter", "Parameters"),
        SyntaxGroup.Tag => L.T("syntax.tag", "Tags"),
        SyntaxGroup.Attribute => L.T("syntax.attribute", "Attributes"),
        _ => group.ToString(),
    };

    // Scope prefixes by group; the longest matching prefix wins ("support.type.property-name" is a
    // property, not a type). Operators, punctuation and markup belong to no group and keep their colors.
    private static readonly (string Prefix, SyntaxGroup? Group)[] Prefixes =
    [
        ("comment", SyntaxGroup.Comment),
        ("punctuation.definition.comment", SyntaxGroup.Comment),

        ("string", SyntaxGroup.String),
        ("punctuation.definition.string", SyntaxGroup.String),
        ("markup.inline.raw", SyntaxGroup.String),
        ("markup.fenced_code", SyntaxGroup.String),

        ("constant", SyntaxGroup.Number),
        ("support.constant", SyntaxGroup.Number),
        ("variable.other.enummember", SyntaxGroup.Number),
        ("variable.other.constant", SyntaxGroup.Number),

        ("keyword", SyntaxGroup.Keyword),
        ("keyword.operator", null), // + = => usually have their own color; word operators below are keywords
        ("keyword.operator.new", SyntaxGroup.Keyword),
        ("keyword.operator.expression", SyntaxGroup.Keyword),
        ("keyword.operator.word", SyntaxGroup.Keyword),
        ("keyword.operator.logical.python", SyntaxGroup.Keyword),
        ("storage", SyntaxGroup.Keyword),
        ("variable.language", SyntaxGroup.Keyword),
        ("meta.preprocessor", SyntaxGroup.Keyword),

        ("entity.name.function", SyntaxGroup.Function),
        ("entity.name.method", SyntaxGroup.Function),
        ("support.function", SyntaxGroup.Function),
        ("meta.function-call", SyntaxGroup.Function),
        ("variable.function", SyntaxGroup.Function),

        ("entity.name.type", SyntaxGroup.Type),
        ("entity.name.class", SyntaxGroup.Type),
        ("entity.name.interface", SyntaxGroup.Type),
        ("entity.name.struct", SyntaxGroup.Type),
        ("entity.name.enum", SyntaxGroup.Type),
        ("entity.name.namespace", SyntaxGroup.Type),
        ("entity.other.inherited-class", SyntaxGroup.Type),
        ("support.type", SyntaxGroup.Type),
        ("support.class", SyntaxGroup.Type),
        ("storage.type.primitive", SyntaxGroup.Type),
        ("keyword.type", SyntaxGroup.Type),

        ("variable", SyntaxGroup.Variable),
        ("meta.definition.variable", SyntaxGroup.Variable),

        ("variable.other.property", SyntaxGroup.Property),
        ("variable.other.object.property", SyntaxGroup.Property),
        ("variable.other.member", SyntaxGroup.Property),
        ("support.type.property-name", SyntaxGroup.Property),
        ("meta.object-literal.key", SyntaxGroup.Property),
        ("entity.name.variable.field", SyntaxGroup.Property),

        ("variable.parameter", SyntaxGroup.Parameter),
        ("entity.name.variable.parameter", SyntaxGroup.Parameter),

        ("entity.name.tag", SyntaxGroup.Tag),
        ("punctuation.definition.tag", SyntaxGroup.Tag),
        ("support.class.component", SyntaxGroup.Tag),

        ("entity.other.attribute-name", SyntaxGroup.Attribute),
    ];

    /// <summary>Scopes a group is shown by: its color in a theme is the one these get.</summary>
    public static IReadOnlyList<string> Representative(SyntaxGroup group) => group switch
    {
        SyntaxGroup.Keyword => ["keyword.control", "keyword", "storage.type", "storage"],
        SyntaxGroup.String => ["string.quoted", "string"],
        SyntaxGroup.Comment => ["comment.line", "comment"],
        SyntaxGroup.Function => ["entity.name.function", "support.function"],
        SyntaxGroup.Type => ["entity.name.type", "entity.name.class", "support.type", "support.class"],
        SyntaxGroup.Number => ["constant.numeric", "constant.language", "constant"],
        SyntaxGroup.Variable => ["variable.other.readwrite", "variable.other", "variable"],
        SyntaxGroup.Property => ["variable.other.property", "variable.other.object.property", "support.type.property-name"],
        SyntaxGroup.Parameter => ["variable.parameter"],
        SyntaxGroup.Tag => ["entity.name.tag"],
        SyntaxGroup.Attribute => ["entity.other.attribute-name"],
        _ => [],
    };

    /// <summary>
    /// The group of a scope selector, or null (operators, punctuation, markup…). For a selector with
    /// ancestors ("meta.tag string") the last part decides.
    /// </summary>
    public static SyntaxGroup? Classify(string scope)
    {
        var last = scope.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        if (last is null)
        {
            return null;
        }

        SyntaxGroup? best = null;
        var bestLength = -1;
        foreach (var (prefix, group) in Prefixes)
        {
            if (IsPrefix(prefix, last) && prefix.Length > bestLength)
            {
                best = group;
                bestLength = prefix.Length;
            }
        }

        return best;
    }

    /// <summary>"keyword" is a prefix of "keyword.control" but not of "keywords".</summary>
    internal static bool IsPrefix(string prefix, string scope) =>
        scope.StartsWith(prefix, StringComparison.Ordinal) && (scope.Length == prefix.Length || scope[prefix.Length] == '.');
}

/// <summary>Reading and changing the rules of an imported theme by group.</summary>
public static class TokenRules
{
    /// <summary>
    /// The color a group shows in these rules: the color its representative scopes get (the most
    /// specific rule wins, the later of equals), or null if the theme does not color them.
    /// </summary>
    public static string? GroupColor(IReadOnlyList<TokenRule> rules, SyntaxGroup group)
    {
        foreach (var scope in SyntaxGroups.Representative(group))
        {
            if (ColorOf(rules, scope) is { } color)
            {
                return color;
            }
        }

        // No rule for the usual scopes: the most frequent color among the group's rules.
        return rules
            .Where(r => r.Foreground is not null && SyntaxGroups.Classify(r.Scope) == group)
            .GroupBy(r => r.Foreground!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault();
    }

    /// <summary>The foreground a single scope gets from the rules (simple selectors only).</summary>
    public static string? ColorOf(IReadOnlyList<TokenRule> rules, string scope)
    {
        string? color = null;
        var bestLength = -1;
        foreach (var rule in rules)
        {
            var selector = rule.Scope.Trim();
            if (rule.Foreground is null || selector.Contains(' ') || !SyntaxGroups.IsPrefix(selector, scope))
            {
                continue;
            }

            if (selector.Length >= bestLength)
            {
                color = rule.Foreground;
                bestLength = selector.Length;
            }
        }

        return color;
    }

    /// <summary>
    /// Gives every rule of a group the new color (font styles stay). If the theme has no rule for the
    /// group, rules for its representative scopes are added, so the change is visible.
    /// </summary>
    public static List<TokenRule> Recolor(IReadOnlyList<TokenRule> rules, SyntaxGroup group, string color)
    {
        var result = new List<TokenRule>(rules.Count);
        var found = false;
        foreach (var rule in rules)
        {
            if (rule.Foreground is not null && SyntaxGroups.Classify(rule.Scope) == group)
            {
                result.Add(rule with { Foreground = color });
                found = true;
            }
            else
            {
                result.Add(rule);
            }
        }

        if (!found)
        {
            result.AddRange(SyntaxGroups.Representative(group).Select(scope => new TokenRule(scope, color)));
        }

        return result;
    }
}
