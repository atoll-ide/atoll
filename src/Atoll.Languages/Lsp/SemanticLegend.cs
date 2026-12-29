using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Atoll.Core.Settings;
using Atoll.Sdk;

namespace Atoll.Languages.Lsp;

/// <summary>
/// Semantic tokens of a server: five numbers for each (line and character from the one before, length, type,
/// modifiers), and the legend from its capabilities that says what the numbers of types and modifiers are.
/// </summary>
internal sealed class SemanticLegend
{
    public static readonly string[] StandardTypes =
    [
        "namespace", "type", "class", "enum", "interface", "struct", "typeParameter", "parameter", "variable", "property",
        "enumMember", "event", "function", "method", "macro", "keyword", "modifier", "comment", "string", "number", "regexp",
        "operator", "decorator",
    ];

    public static readonly string[] StandardModifiers =
    [
        "declaration", "definition", "readonly", "static", "deprecated", "abstract", "async", "modification", "documentation",
        "defaultLibrary",
    ];

    private readonly string?[] _types; // null: not a name, the grammar colors it
    private readonly string[] _modifiers;
    private readonly Dictionary<int, IReadOnlyList<string>> _modifierSets = new();

    private SemanticLegend(string?[] types, string[] modifiers, bool full)
    {
        _types = types;
        _modifiers = modifiers;
        Full = full;
    }

    /// <summary>Whether the server answers for the whole document at once.</summary>
    public bool Full { get; }

    public static SemanticLegend? Read(JsonElement capabilities)
    {
        if (!capabilities.TryGetProperty("semanticTokensProvider", out var provider) || provider.ValueKind != JsonValueKind.Object
            || !provider.TryGetProperty("legend", out var legend) || legend.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var full = On("full");
        return full || On("range")
            ? new SemanticLegend(Names("tokenTypes").Select(t => SemanticKind.IsName(t) ? t : null).ToArray(), Names("tokenModifiers"), full)
            : null;

        bool On(string name) => provider.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.Object;

        string[] Names(string name) => legend.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(n => n.ValueKind == JsonValueKind.String ? n.GetString()! : "").ToArray()
            : [];
    }

    /// <summary>The names among the tokens. Called on the UI thread, like everything that reads a document.</summary>
    public IReadOnlyList<SemanticToken> ToTokens(JsonElement result, IEditorDocument document)
    {
        var tokens = new List<SemanticToken>();
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return tokens;
        }

        Span<int> token = stackalloc int[5];
        int line = 0, character = 0, lineStart = 0, at = 0, end = 0;
        foreach (var number in data.EnumerateArray())
        {
            token[at++] = number.TryGetInt32(out var value) ? value : 0;
            if (at < 5)
            {
                continue;
            }

            at = 0;
            if (token[0] != 0)
            {
                line += token[0];
                character = 0;
                lineStart = document.GetOffset(line, 0);
            }

            character += token[1];
            if (token[3] < 0 || token[3] >= _types.Length || _types[token[3]] is not { } type)
            {
                continue;
            }

            var start = lineStart + character;
            if (start < end || token[2] <= 0 || start + token[2] > document.Length)
            {
                continue; // out of order, or about another text than the one here
            }

            end = start + token[2];
            tokens.Add(new SemanticToken(start, end, type, ModifiersOf(token[4])));
        }

        return tokens;
    }

    private IReadOnlyList<string> ModifiersOf(int bits)
    {
        if (!_modifierSets.TryGetValue(bits, out var set))
        {
            _modifierSets[bits] = set = _modifiers.Where((_, i) => i < 32 && (bits >> i & 1) != 0).ToArray();
        }

        return set;
    }
}
