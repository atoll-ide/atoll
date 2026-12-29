using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Editing;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.Languages.Lsp;

/// <summary>
/// <see cref="ILanguageFeatures"/> through the language server of each document: formatting, rename,
/// references, symbols, quick fixes, folding, highlights. Null means "no server for this document,
/// or it cannot do this" — the IDE then falls back (folding by indentation) or says so.
/// </summary>
public sealed partial class LanguageServerManager : ILanguageFeatures
{
    /// <summary>The last diagnostics of each document as the server sent them (code actions need them back).</summary>
    private readonly Dictionary<IEditorDocument, List<LspDiagnostic>> _rawDiagnostics = new();

    public async Task<IReadOnlyList<FileTextEdit>?> FormatAsync(IEditorDocument document, (int Start, int End)? range,
        FormattingOptions options, CancellationToken cancellationToken) =>
        (await ClientForAsync(document, cancellationToken)) is { } client ? await client.FormatAsync(document, range, options, cancellationToken) : null;

    public async Task<RenameTarget?> PrepareRenameAsync(IEditorDocument document, int offset, CancellationToken cancellationToken)
    {
        if (await ClientForAsync(document, cancellationToken) is not { HasRename: true } client)
        {
            return null;
        }

        var prepared = await client.PrepareRenameAsync(document, offset, cancellationToken);
        var word = WordRange(document, offset);
        if (prepared?.Range is { } range)
        {
            var start = document.GetOffset(range.StartLine, range.StartCharacter);
            var end = document.GetOffset(range.EndLine, range.EndCharacter);
            return new RenameTarget(start, end, prepared.Placeholder ?? document.GetText(start, Math.Max(0, end - start)));
        }

        if (word.End <= word.Start)
        {
            throw new LanguageFeatureException(L.T("lsp.putCaretOnName", "put the cursor on a name"));
        }

        var text = document.GetText(word.Start, word.End - word.Start);
        return new RenameTarget(word.Start, word.End, prepared?.Placeholder ?? text);
    }

    public async Task<WorkspaceEdit?> RenameAsync(IEditorDocument document, int offset, string newName, CancellationToken cancellationToken) =>
        (await ClientForAsync(document, cancellationToken)) is { HasRename: true } client ? await client.RenameAsync(document, offset, newName, cancellationToken) : null;

    /// <summary>From the servers that run: one is not started for a file only because it moves.</summary>
    public async Task<WorkspaceEdit?> GetMoveEditsAsync(string from, string to, CancellationToken cancellationToken)
    {
        var edits = new List<FileTextEdit>();
        foreach (var client in _servers.Values.Select(s => s.Client).OfType<LspClient>().Where(c => c.HasMoveEdits).ToList())
        {
            try
            {
                edits.AddRange((await client.MoveEditsAsync(from, to, cancellationToken)).Edits);
            }
            catch (LanguageFeatureException)
            {
                // One server without an answer: the file moves all the same.
            }
        }

        return edits.Count > 0 ? new WorkspaceEdit(edits) : null;
    }

    public async Task<IReadOnlyList<SourceLocation>?> FindAsync(NavigationKind kind, IEditorDocument document, int offset,
        CancellationToken cancellationToken) =>
        (await ClientForAsync(document, cancellationToken)) is { } client ? await client.FindAsync(kind, document, offset, cancellationToken) : null;

    public async Task<IReadOnlyList<DocumentSymbolInfo>?> GetDocumentSymbolsAsync(IEditorDocument document, CancellationToken cancellationToken) =>
        (await ClientForAsync(document, cancellationToken)) is { } client ? await client.DocumentSymbolsAsync(document, cancellationToken) : null;

    /// <summary>All running servers that can search symbols, together (a project may mix languages).</summary>
    public async Task<IReadOnlyList<WorkspaceSymbolInfo>?> GetWorkspaceSymbolsAsync(string query, CancellationToken cancellationToken)
    {
        var clients = _servers.Values.Select(s => s.Client).OfType<LspClient>().Where(c => c.HasWorkspaceSymbols).ToList();
        if (clients.Count == 0)
        {
            return null;
        }

        var results = await Task.WhenAll(clients.Select(async c =>
        {
            try
            {
                return await c.WorkspaceSymbolsAsync(query, cancellationToken) ?? new List<WorkspaceSymbolInfo>();
            }
            catch (LanguageFeatureException)
            {
                return new List<WorkspaceSymbolInfo>();
            }
        }));
        return results.SelectMany(r => r).ToList();
    }

    public async Task<IReadOnlyList<CodeActionInfo>?> GetCodeActionsAsync(IEditorDocument document, int start, int end,
        CancellationToken cancellationToken)
    {
        if (await ClientForAsync(document, cancellationToken) is not { HasCodeActions: true } client)
        {
            return null;
        }

        // The diagnostics on the lines of the range: quick fixes are offered for them.
        var (startLine, _) = document.GetPosition(start);
        var (endLine, _) = document.GetPosition(end);
        var diagnostics = _rawDiagnostics.TryGetValue(document, out var list)
            ? list.Where(d => d.StartLine <= endLine && d.EndLine >= startLine && d.Raw.ValueKind == JsonValueKind.Object)
                .Select(d => d.Raw).ToList()
            : new List<JsonElement>();

        var actions = await client.CodeActionsAsync(document, start, end, diagnostics, cancellationToken);
        return actions?
            .Select(a => new CodeActionInfo(a.Title, a.Kind, a.IsPreferred, new ActionToken(client, a), a.Disabled))
            .ToList();
    }

    public async Task<string?> RunCodeActionAsync(CodeActionInfo action, CancellationToken cancellationToken)
    {
        if (action.Token is not ActionToken { Client: var client, Action: var codeAction })
        {
            return L.T("lsp.otherSource", "this action comes from another source");
        }

        try
        {
            var raw = codeAction.Raw;
            var lspAction = codeAction;
            if (!codeAction.HasEdit && codeAction.Command is null)
            {
                raw = await client.ResolveCodeActionAsync(raw, cancellationToken);
                lspAction = codeAction with { Raw = raw };
            }

            if (raw.TryGetProperty("edit", out var edit) && edit.ValueKind == JsonValueKind.Object)
            {
                await _host.Editor.ApplyEditAsync(LspFeatureMapping.ToWorkspaceEdit(edit));
            }

            if (lspAction.Command is { } command)
            {
                await client.ExecuteCommandAsync(command, cancellationToken);
            }

            return null;
        }
        catch (LanguageFeatureException ex)
        {
            return ex.Message;
        }
    }

    public async Task<IReadOnlyList<FoldingRangeInfo>?> GetFoldingRangesAsync(IEditorDocument document, CancellationToken cancellationToken) =>
        (await ClientForAsync(document, cancellationToken)) is { } client ? await client.FoldingRangesAsync(document, cancellationToken) : null;

    public async Task<IReadOnlyList<HighlightRange>?> GetHighlightsAsync(IEditorDocument document, int offset, CancellationToken cancellationToken)
    {
        if (await ClientForAsync(document, cancellationToken) is not { } client || await client.HighlightsAsync(document, offset, cancellationToken) is not { } ranges)
        {
            return null;
        }

        return ranges
            .Select(r => new HighlightRange(document.GetOffset(r.Range.StartLine, r.Range.StartCharacter),
                document.GetOffset(r.Range.EndLine, r.Range.EndCharacter), r.IsWrite))
            .Where(h => h.EndOffset > h.StartOffset)
            .ToList();
    }

    /// <summary>Languages whose names may contain "-" (Get-ChildItem, background-color, my-element).</summary>
    private static readonly HashSet<string> DashedNameLanguages = new(StringComparer.Ordinal)
    {
        "powershell", "css", "scss", "less", "html", "xml", "xsl", "yaml",
    };

    private static (int Start, int End) WordRange(IEditorDocument document, int offset)
    {
        var dash = DashedNameLanguages.Contains(document.LanguageId);
        var text = document.GetText();
        var start = Math.Clamp(offset, 0, text.Length);
        var end = start;
        while (start > 0 && IsNameChar(text[start - 1]))
        {
            start--;
        }

        while (end < text.Length && IsNameChar(text[end]))
        {
            end++;
        }

        while (start < end && text[start] == '-')
        {
            start++;
        }

        while (end > start && text[end - 1] == '-')
        {
            end--;
        }

        return (start, end);

        bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' || (dash && c == '-');
    }

    /// <summary>What <see cref="CodeActionInfo.Token"/> holds: the server and its action.</summary>
    private sealed record ActionToken(LspClient Client, LspCodeAction Action);
}
