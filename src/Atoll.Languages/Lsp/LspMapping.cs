using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Atoll.Core.Editing;
using Atoll.Sdk;

namespace Atoll.Languages.Lsp;

/// <summary>A completion item from a server, with where its text edit starts (when it has one).</summary>
/// <param name="Documentation">The item's documentation (plain text or markdown), when the server sends it with the list.</param>
/// <param name="Raw">The item as the server sent it: completionItem/resolve takes it back unchanged.</param>
public sealed record LspCompletion(CodeCompletionItem Item, int? EditStartLine, int? EditStartCharacter, string? Documentation = null,
    JsonElement Raw = default);

/// <summary>What completionItem/resolve added to an item; null parts were not sent.</summary>
public sealed record LspResolved(string? Detail, string? Documentation, IReadOnlyList<CompletionTextEdit>? AdditionalEdits);

/// <summary>A diagnostic from a server in LSP positions (zero-based line / character).</summary>
public sealed record LspDiagnostic(int StartLine, int StartCharacter, int EndLine, int EndCharacter,
    DiagnosticSeverity Severity, string Message, string? Code, JsonElement Raw = default)
{
    /// <summary>DiagnosticTag: 1 unnecessary, 2 deprecated.</summary>
    public bool HasTag(int tag) => Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("tags", out var tags)
        && tags.ValueKind == JsonValueKind.Array && tags.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.Number && t.GetInt32() == tag);
}

/// <summary>Hover text as markdown, with the range of code it is about (LSP positions) when the server gives one.</summary>
public sealed record LspHover(string Markdown, int? StartLine, int? StartCharacter, int? EndLine, int? EndCharacter);

/// <summary>Turns LSP JSON into the IDE's types. Pure functions, easy to test.</summary>
public static class LspMapping
{
    public static string PathToUri(string path) => new Uri(path).AbsoluteUri;

    /// <summary>
    /// File path of a "file://" URI; also accepts the encoded drive colon some servers send ("file:///d%3A/x").
    /// Only the colon is decoded by hand: LocalPath decodes the rest, and decoding everything first
    /// would break paths with "#" or "%" in them.
    /// </summary>
    public static string UriToPath(string uri) =>
        new Uri(uri.Replace("%3A", ":", StringComparison.Ordinal).Replace("%3a", ":", StringComparison.Ordinal)).LocalPath;

    /// <summary>Items of a completion result: an array, or a CompletionList with "items".</summary>
    public static List<LspCompletion> ToCompletions(JsonElement result)
    {
        var list = new List<LspCompletion>();
        var items = result.ValueKind switch
        {
            JsonValueKind.Array => result,
            JsonValueKind.Object when result.TryGetProperty("items", out var i) && i.ValueKind == JsonValueKind.Array => i,
            _ => default,
        };
        if (items.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in items.EnumerateArray())
        {
            var label = Str(item, "label");
            if (string.IsNullOrEmpty(label))
            {
                continue;
            }

            var kind = item.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.Number ? Kind(k.GetInt32()) : CodeCompletionKind.Other;
            var detail = Str(item, "detail");
            if (string.IsNullOrEmpty(detail) && item.TryGetProperty("labelDetails", out var labelDetails))
            {
                detail = Str(labelDetails, "description") ?? Str(labelDetails, "detail");
            }

            var isSnippet = item.TryGetProperty("insertTextFormat", out var format) && format.ValueKind == JsonValueKind.Number
                            && format.GetInt32() == 2;

            string? insert = null;
            int? editLine = null;
            int? editCharacter = null;
            if (item.TryGetProperty("textEdit", out var edit) && edit.ValueKind == JsonValueKind.Object)
            {
                insert = Str(edit, "newText");
                // TextEdit has "range"; InsertReplaceEdit has "insert" and "replace".
                var range = edit.TryGetProperty("range", out var r) ? r : edit.TryGetProperty("insert", out var ins) ? ins : default;
                if (range.ValueKind == JsonValueKind.Object && range.TryGetProperty("start", out var start))
                {
                    editLine = IntOf(start, "line");
                    editCharacter = IntOf(start, "character");
                }
            }

            insert ??= Str(item, "insertText") ?? label;
            var filter = Str(item, "filterText");
            var documentation = Documentation(item);
            list.Add(new LspCompletion(
                new CodeCompletionItem(label, insert, kind, string.IsNullOrWhiteSpace(detail) ? null : OneLine(detail), isSnippet, Str(item, "sortText"),
                    string.IsNullOrEmpty(filter) || filter == label ? null : filter,
                    Preselect: item.TryGetProperty("preselect", out var preselect) && preselect.ValueKind == JsonValueKind.True,
                    Documentation: documentation,
                    FullDetail: detail is not null && detail.Trim().Contains('\n') ? detail.Trim() : null,
                    AdditionalEdits: AdditionalEdits(item),
                    CommitCharacters: CommitCharacters(item, "commitCharacters")),
                editLine, editCharacter, documentation, item));
        }

        return list;
    }

    /// <summary>"additionalTextEdits": TextEdit[] (an import to add at the top), or null when there are none.</summary>
    public static IReadOnlyList<CompletionTextEdit>? AdditionalEdits(JsonElement item)
    {
        if (!item.TryGetProperty("additionalTextEdits", out var edits) || edits.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var list = new List<CompletionTextEdit>();
        foreach (var edit in edits.EnumerateArray())
        {
            if (edit.ValueKind == JsonValueKind.Object && edit.TryGetProperty("range", out var range)
                && range.TryGetProperty("start", out var start) && range.TryGetProperty("end", out var end)
                && IntOf(start, "line") is { } sl && IntOf(start, "character") is { } sc && IntOf(end, "line") is { } el && IntOf(end, "character") is { } ec)
            {
                list.Add(new CompletionTextEdit(sl, sc, el, ec, Str(edit, "newText") ?? ""));
            }
        }

        return list.Count > 0 ? list : null;
    }

    /// <summary>One-character strings of an array ("commitCharacters", "allCommitCharacters") joined, or null.</summary>
    public static string? CommitCharacters(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var chars) || chars.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var text = string.Concat(chars.EnumerateArray().Select(c => c.ValueKind == JsonValueKind.String ? c.GetString() : null)
            .Where(c => c is { Length: 1 }));
        return text.Length > 0 ? text : null;
    }

    /// <summary>The most diagnostics kept per file: beyond that the list is useless and only eats memory.</summary>
    public const int MaxDiagnostics = 1000;

    public static List<LspDiagnostic> ToDiagnostics(JsonElement diagnostics, int max = MaxDiagnostics)
    {
        var list = new List<LspDiagnostic>();
        if (diagnostics.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var d in diagnostics.EnumerateArray())
        {
            if (list.Count >= max)
            {
                break;
            }

            if (!d.TryGetProperty("range", out var range) || !range.TryGetProperty("start", out var start)
                || !range.TryGetProperty("end", out var end))
            {
                continue;
            }

            var severity = d.TryGetProperty("severity", out var s) && s.ValueKind == JsonValueKind.Number
                ? (DiagnosticSeverity)Math.Clamp(s.GetInt32(), 1, 4)
                : DiagnosticSeverity.Error;
            var code = d.TryGetProperty("code", out var c)
                ? c.ValueKind switch
                {
                    JsonValueKind.Number => c.GetRawText(),
                    JsonValueKind.String => c.GetString(),
                    _ => null,
                }
                : null;

            list.Add(new LspDiagnostic(IntOf(start, "line") ?? 0, IntOf(start, "character") ?? 0,
                IntOf(end, "line") ?? 0, IntOf(end, "character") ?? 0, severity, Str(d, "message") ?? "", code, d.Clone()));
        }

        return list;
    }

    // ---------- Hover ----------

    /// <summary>
    /// Hover contents as markdown: MarkupContent, a MarkedString (markdown text, or { language, value }
    /// which becomes a fenced code block) or an array of them. Null when there is nothing to show.
    /// </summary>
    public static LspHover? ToHover(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("contents", out var contents))
        {
            return null;
        }

        var parts = new List<string>();
        if (contents.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in contents.EnumerateArray())
            {
                AddMarked(part, parts);
            }
        }
        else
        {
            AddMarked(contents, parts);
        }

        var markdown = string.Join("\n\n", parts.Where(p => p.Trim().Length > 0)).Trim();
        if (markdown.Length == 0)
        {
            return null;
        }

        int? startLine = null, startCharacter = null, endLine = null, endCharacter = null;
        if (result.TryGetProperty("range", out var range) && range.ValueKind == JsonValueKind.Object
            && range.TryGetProperty("start", out var start) && range.TryGetProperty("end", out var end))
        {
            startLine = IntOf(start, "line");
            startCharacter = IntOf(start, "character");
            endLine = IntOf(end, "line");
            endCharacter = IntOf(end, "character");
        }

        return new LspHover(markdown, startLine, startCharacter, endLine, endCharacter);
    }

    private static void AddMarked(JsonElement part, List<string> parts)
    {
        switch (part.ValueKind)
        {
            case JsonValueKind.String:
                parts.Add(part.GetString() ?? "");
                break;
            case JsonValueKind.Object when part.TryGetProperty("language", out var language):
                parts.Add($"```{language.GetString()}\n{Str(part, "value")}\n```");
                break;
            case JsonValueKind.Object:
                parts.Add(Str(part, "value") ?? "");
                break;
        }
    }

    // ---------- Signature help ----------

    /// <summary>
    /// SignatureHelp → ours. A parameter's label is either its text (found inside the signature label,
    /// after the previous parameter) or a [start, end] pair of offsets into it.
    /// </summary>
    public static SignatureHelp? ToSignatureHelp(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("signatures", out var signatures)
            || signatures.ValueKind != JsonValueKind.Array || signatures.GetArrayLength() == 0)
        {
            return null;
        }

        var list = new List<SignatureInfo>();
        foreach (var signature in signatures.EnumerateArray())
        {
            var label = Str(signature, "label") ?? "";
            var parameters = new List<ParameterInfo>();
            if (signature.TryGetProperty("parameters", out var ps) && ps.ValueKind == JsonValueKind.Array)
            {
                var searchFrom = Math.Max(0, label.IndexOf('(') + 1);
                foreach (var parameter in ps.EnumerateArray())
                {
                    var (start, end) = (0, 0);
                    if (parameter.TryGetProperty("label", out var pl))
                    {
                        if (pl.ValueKind == JsonValueKind.Array && pl.GetArrayLength() == 2)
                        {
                            start = Math.Clamp(pl[0].GetInt32(), 0, label.Length);
                            end = Math.Clamp(pl[1].GetInt32(), start, label.Length);
                        }
                        else if (pl.ValueKind == JsonValueKind.String && pl.GetString() is { Length: > 0 } text)
                        {
                            var index = label.IndexOf(text, Math.Min(searchFrom, label.Length), StringComparison.Ordinal);
                            if (index >= 0)
                            {
                                (start, end) = (index, index + text.Length);
                            }
                        }
                    }

                    searchFrom = Math.Max(searchFrom, end);
                    parameters.Add(new ParameterInfo(start, end, Documentation(parameter)));
                }
            }

            list.Add(new SignatureInfo(label, Documentation(signature), parameters, IntOf(signature, "activeParameter")));
        }

        var active = Math.Clamp(IntOf(result, "activeSignature") ?? 0, 0, list.Count - 1);
        return new SignatureHelp(list, active, IntOf(result, "activeParameter") ?? 0);
    }

    /// <summary>
    /// The details a completionItem/resolve answer adds to an item: detail (a type or signature, as
    /// sent, possibly several lines) and documentation. Null parts were not sent; the caller keeps what it had.
    /// </summary>
    public static (string? Detail, string? Documentation) ToResolvedDetails(JsonElement resolved)
    {
        var all = ToResolved(resolved);
        return (all.Detail, all.Documentation);
    }

    /// <summary>Everything a completionItem/resolve answer adds: details, documentation, extra edits (auto-import).</summary>
    public static LspResolved ToResolved(JsonElement resolved) =>
        resolved.ValueKind != JsonValueKind.Object
            ? new LspResolved(null, null, null)
            : new LspResolved(ResolvedDetail(resolved), Documentation(resolved), AdditionalEdits(resolved));

    private static string? ResolvedDetail(JsonElement resolved)
    {

        var detail = Str(resolved, "detail");
        if (string.IsNullOrWhiteSpace(detail) && resolved.TryGetProperty("labelDetails", out var labelDetails) && labelDetails.ValueKind == JsonValueKind.Object)
        {
            detail = Str(labelDetails, "description") ?? Str(labelDetails, "detail");
        }

        return string.IsNullOrWhiteSpace(detail) ? null : detail.Trim();
    }

    /// <summary>The first line of a detail, for the list row.</summary>
    public static string FirstLine(string detail) => OneLine(detail);

    /// <summary>"documentation": a string or MarkupContent.</summary>
    private static string? Documentation(JsonElement element)
    {
        if (!element.TryGetProperty("documentation", out var documentation))
        {
            return null;
        }

        var text = documentation.ValueKind switch
        {
            JsonValueKind.String => documentation.GetString(),
            JsonValueKind.Object => Str(documentation, "value"),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    // ---------- Definitions ----------

    /// <summary>Location, Location[] or LocationLink[] (where targetSelectionRange is the name) → file positions.</summary>
    public static List<SourceLocation> ToLocations(JsonElement result)
    {
        var list = new List<SourceLocation>();
        if (result.ValueKind == JsonValueKind.Object)
        {
            AddLocation(result, list);
        }
        else if (result.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in result.EnumerateArray())
            {
                AddLocation(item, list);
            }
        }

        return list;
    }

    private static void AddLocation(JsonElement item, List<SourceLocation> list)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var uri = Str(item, "uri") ?? Str(item, "targetUri");
        var range = item.TryGetProperty("range", out var r) ? r
            : item.TryGetProperty("targetSelectionRange", out var sr) ? sr
            : item.TryGetProperty("targetRange", out var tr) ? tr
            : default;
        if (uri is null || !uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || range.ValueKind != JsonValueKind.Object
            || !range.TryGetProperty("start", out var start) || !range.TryGetProperty("end", out var end))
        {
            return;
        }

        string path;
        try
        {
            path = UriToPath(uri);
        }
        catch (UriFormatException)
        {
            return;
        }

        list.Add(new SourceLocation(path, IntOf(start, "line") ?? 0, IntOf(start, "character") ?? 0,
            IntOf(end, "line") ?? 0, IntOf(end, "character") ?? 0));
    }

    /// <summary>LSP CompletionItemKind (1-based numbers) → our kinds.</summary>
    public static CodeCompletionKind Kind(int lspKind) => lspKind switch
    {
        2 or 4 => CodeCompletionKind.Method,
        3 => CodeCompletionKind.Function,
        5 or 23 => CodeCompletionKind.Field,
        6 => CodeCompletionKind.Variable,
        7 or 22 or 25 => CodeCompletionKind.Class,
        8 => CodeCompletionKind.Interface,
        9 => CodeCompletionKind.Module,
        10 => CodeCompletionKind.Property,
        12 or 20 or 21 => CodeCompletionKind.Constant,
        13 => CodeCompletionKind.Enum,
        14 => CodeCompletionKind.Keyword,
        15 => CodeCompletionKind.Snippet,
        17 or 19 => CodeCompletionKind.File,
        18 => CodeCompletionKind.Reference,
        1 => CodeCompletionKind.Text,
        _ => CodeCompletionKind.Other,
    };

    private static string OneLine(string text)
    {
        var line = text.Split('\n', 2)[0].Trim();
        return line.Length > 80 ? line[..80] + "…" : line;
    }

    internal static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static int? IntOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;
}
