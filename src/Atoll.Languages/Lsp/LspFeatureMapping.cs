using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Atoll.Core.Editing;
using Atoll.Sdk;
using static Atoll.Languages.Lsp.LspMapping;
using Atoll.Core.Localization;

namespace Atoll.Languages.Lsp;

/// <summary>A range in LSP positions (zero-based line, UTF-16 character).</summary>
public readonly record struct LspRange(int StartLine, int StartCharacter, int EndLine, int EndCharacter);

/// <summary>prepareRename: the name's range (if given) and the text to start from (if given).</summary>
public sealed record LspRenameTarget(LspRange? Range, string? Placeholder);

/// <summary>A code action or command as the server sent it (<see cref="Raw"/> goes back for resolve/execute).</summary>
public sealed record LspCodeAction(string Title, string? Kind, bool IsPreferred, string? Disabled, JsonElement Raw)
{
    public bool HasEdit => Raw.TryGetProperty("edit", out var edit) && edit.ValueKind == JsonValueKind.Object;

    /// <summary>The command to run: the action's "command", or the action itself when it is a bare Command.</summary>
    public JsonElement? Command =>
        Raw.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.Object ? command
        : Raw.TryGetProperty("command", out var name) && name.ValueKind == JsonValueKind.String ? Raw
        : null;
}

/// <summary>Results of the requests behind <c>ILanguageFeatures</c> → our types.</summary>
public static class LspFeatureMapping
{
    /// <summary>The label is a text or a list of parts.</summary>
    public static List<InlayHint> ToInlayHints(JsonElement result, IEditorDocument document)
    {
        var hints = new List<InlayHint>();
        if (result.ValueKind != JsonValueKind.Array)
        {
            return hints;
        }

        foreach (var hint in result.EnumerateArray())
        {
            if (hint.ValueKind != JsonValueKind.Object || !hint.TryGetProperty("position", out var position)
                || !hint.TryGetProperty("label", out var label))
            {
                continue;
            }

            var text = label.ValueKind switch
            {
                JsonValueKind.String => label.GetString() ?? "",
                JsonValueKind.Array => string.Concat(label.EnumerateArray().Select(p => LspMapping.Str(p, "value"))),
                _ => "",
            };
            var kind = LspMapping.IntOf(hint, "kind") switch { 1 => InlayHintKind.Type, 2 => InlayHintKind.Parameter, _ => InlayHintKind.Other };
            hints.Add(new InlayHint(document.GetOffset(LspMapping.IntOf(position, "line") ?? 0, LspMapping.IntOf(position, "character") ?? 0),
                text, kind, On(hint, "paddingLeft"), On(hint, "paddingRight")));
        }

        return hints;

        static bool On(JsonElement hint, string name) => hint.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    }

    public static LspRange? Range(JsonElement range)
    {
        if (range.ValueKind != JsonValueKind.Object || !range.TryGetProperty("start", out var start)
            || !range.TryGetProperty("end", out var end))
        {
            return null;
        }

        return new LspRange(IntOf(start, "line") ?? 0, IntOf(start, "character") ?? 0, IntOf(end, "line") ?? 0,
            IntOf(end, "character") ?? 0);
    }

    private static string? PathOf(string? uri)
    {
        if (uri is null || !uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            return UriToPath(uri);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    /// <summary>TextEdit[] of one file.</summary>
    public static List<FileTextEdit> ToTextEdits(JsonElement edits, string path)
    {
        var list = new List<FileTextEdit>();
        if (edits.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var edit in edits.EnumerateArray())
        {
            if (edit.ValueKind == JsonValueKind.Object && edit.TryGetProperty("range", out var r) && Range(r) is { } range)
            {
                list.Add(new FileTextEdit(path, range.StartLine, range.StartCharacter, range.EndLine, range.EndCharacter,
                    Str(edit, "newText") ?? ""));
            }
        }

        return list;
    }

    /// <summary>
    /// WorkspaceEdit: "documentChanges" (TextDocumentEdit; file create/rename/delete are not supported and
    /// skipped) or "changes" (uri → TextEdit[]).
    /// </summary>
    public static WorkspaceEdit ToWorkspaceEdit(JsonElement edit)
    {
        var list = new List<FileTextEdit>();
        if (edit.ValueKind != JsonValueKind.Object)
        {
            return WorkspaceEdit.Empty;
        }

        if (edit.TryGetProperty("documentChanges", out var documentChanges) && documentChanges.ValueKind == JsonValueKind.Array)
        {
            foreach (var change in documentChanges.EnumerateArray())
            {
                if (change.ValueKind == JsonValueKind.Object && change.TryGetProperty("textDocument", out var document)
                    && PathOf(Str(document, "uri")) is { } path && change.TryGetProperty("edits", out var edits))
                {
                    list.AddRange(ToTextEdits(edits, path));
                }
            }
        }
        else if (edit.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Object)
        {
            foreach (var file in changes.EnumerateObject())
            {
                if (PathOf(file.Name) is { } path)
                {
                    list.AddRange(ToTextEdits(file.Value, path));
                }
            }
        }

        return new WorkspaceEdit(list);
    }

    /// <summary>prepareRename result: Range, { range, placeholder } or { defaultBehavior }; null when nothing can be renamed.</summary>
    public static LspRenameTarget? ToRenameTarget(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (result.TryGetProperty("range", out var range))
        {
            return new LspRenameTarget(Range(range), Str(result, "placeholder"));
        }

        if (result.TryGetProperty("defaultBehavior", out _))
        {
            return new LspRenameTarget(null, null);
        }

        return Range(result) is { } plain ? new LspRenameTarget(plain, null) : null;
    }

    /// <summary>DocumentSymbol[] (nested) or SymbolInformation[] (flat, nested here by their ranges).</summary>
    public static List<DocumentSymbolInfo> ToDocumentSymbols(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Array)
        {
            return new List<DocumentSymbolInfo>();
        }

        var items = result.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).ToList();
        if (items.Count > 0 && items[0].TryGetProperty("location", out _))
        {
            var flat = new List<DocumentSymbolInfo>();
            foreach (var item in items)
            {
                if (item.TryGetProperty("location", out var location) && location.TryGetProperty("range", out var r)
                    && Range(r) is { } range)
                {
                    flat.Add(Symbol(item, range, range, Array.Empty<DocumentSymbolInfo>()));
                }
            }

            return SymbolOutline.Nest(flat);
        }

        return items.Select(ToDocumentSymbol).OfType<DocumentSymbolInfo>().ToList();
    }

    private static DocumentSymbolInfo? ToDocumentSymbol(JsonElement item)
    {
        if (!item.TryGetProperty("range", out var r) || Range(r) is not { } range)
        {
            return null;
        }

        var selection = item.TryGetProperty("selectionRange", out var s) && Range(s) is { } sel ? sel : range;
        var children = item.TryGetProperty("children", out var c) && c.ValueKind == JsonValueKind.Array
            ? c.EnumerateArray().Select(ToDocumentSymbol).OfType<DocumentSymbolInfo>().ToList()
            : new List<DocumentSymbolInfo>();
        return Symbol(item, range, selection, children);
    }

    private static DocumentSymbolInfo Symbol(JsonElement item, LspRange range, LspRange name, IReadOnlyList<DocumentSymbolInfo> children) =>
        new(Str(item, "name") ?? "", Str(item, "detail") ?? Str(item, "containerName"), KindOf(item),
            range.StartLine, range.StartCharacter, range.EndLine, range.EndCharacter, name.StartLine, name.StartCharacter, children);

    private static SymbolKind KindOf(JsonElement item) =>
        IntOf(item, "kind") is { } kind && kind is >= 1 and <= 26 ? (SymbolKind)kind : SymbolKind.Variable;

    /// <summary>SymbolInformation[] or WorkspaceSymbol[] (whose location may have no range: then the file's start).</summary>
    public static List<WorkspaceSymbolInfo> ToWorkspaceSymbols(JsonElement result)
    {
        var list = new List<WorkspaceSymbolInfo>();
        if (result.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in result.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("location", out var location)
                || PathOf(Str(location, "uri")) is not { } path)
            {
                continue;
            }

            var range = location.TryGetProperty("range", out var r) ? Range(r) : null;
            list.Add(new WorkspaceSymbolInfo(Str(item, "name") ?? "", Str(item, "containerName"), KindOf(item), path,
                range?.StartLine ?? 0, range?.StartCharacter ?? 0));
        }

        return list;
    }

    /// <summary>(Command | CodeAction)[].</summary>
    public static List<LspCodeAction> ToCodeActions(JsonElement result)
    {
        var list = new List<LspCodeAction>();
        if (result.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in result.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Str(item, "title") is not { Length: > 0 } title)
            {
                continue;
            }

            var disabled = item.TryGetProperty("disabled", out var d) && d.ValueKind == JsonValueKind.Object
                ? Str(d, "reason") ?? L.T("lsp.unavailable", "unavailable")
                : null;
            var preferred = item.TryGetProperty("isPreferred", out var p) && p.ValueKind == JsonValueKind.True;
            list.Add(new LspCodeAction(title, Str(item, "kind"), preferred, disabled, item.Clone()));
        }

        return list;
    }

    public static List<FoldingRangeInfo> ToFoldingRanges(JsonElement result)
    {
        var list = new List<FoldingRangeInfo>();
        if (result.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in result.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && IntOf(item, "startLine") is { } start && IntOf(item, "endLine") is { } end
                && end > start)
            {
                list.Add(new FoldingRangeInfo(start, end, Str(item, "kind")));
            }
        }

        return list;
    }

    /// <summary>DocumentHighlight[]: ranges and whether each is a write (kind 3).</summary>
    public static List<(LspRange Range, bool IsWrite)> ToHighlights(JsonElement result)
    {
        var list = new List<(LspRange, bool)>();
        if (result.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in result.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("range", out var r) && Range(r) is { } range)
            {
                list.Add((range, IntOf(item, "kind") == 3));
            }
        }

        return list;
    }
}
