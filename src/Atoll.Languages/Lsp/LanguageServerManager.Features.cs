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
    /// <summary>
    /// One server formats: the additional ones the project has a config for are asked first (waiting while they start,
    /// so that saving does not format in another style meanwhile), then the main one.
    /// </summary>
    public async Task<IReadOnlyList<FileTextEdit>?> FormatAsync(IEditorDocument document, (int Start, int End)? range,
        FormattingOptions options, CancellationToken cancellationToken)
    {
        foreach (var entry in EntriesOf(document).Where(e => e.Definition is { Additional: true, Formats: true }).ToList())
        {
            await entry.Ready.Task.WaitAsync(cancellationToken);
            if (entry.Opened.Contains(document) && entry.Client is { } formatter
                && await formatter.FormatAsync(document, range, options, cancellationToken) is { } edits)
            {
                return KeepLineBreaks(document.GetText(), edits);
            }
        }

        return await ClientForAsync(document, cancellationToken) is { } client ? await client.FormatAsync(document, range, options, cancellationToken) : null;
    }

    /// <summary>
    /// The file keeps its line breaks: a formatter of the project writes the ones of its config, "\n" without one
    /// (Biome replaces every "\r\n"), and Windows files would change in every line.
    /// </summary>
    internal static IReadOnlyList<FileTextEdit> KeepLineBreaks(string text, IReadOnlyList<FileTextEdit> edits) =>
        text.Contains("\r\n", StringComparison.Ordinal)
            ? edits.Select(e => e with { NewText = e.NewText.Replace("\r\n", "\n").Replace("\n", "\r\n") }).ToList()
            : edits;

    /// <summary>
    /// The additional servers' own "fix all" (source.fixAll), one after another. The main server is left out: what a
    /// compiler takes for a fix (removing code it finds unreachable) is not what the project's rules ask for.
    /// </summary>
    public async Task<int?> FixAllAsync(IEditorDocument document, CancellationToken cancellationToken)
    {
        int? changes = null;
        foreach (var entry in EntriesOf(document).Where(e => e.Definition.Additional).ToList())
        {
            await entry.Ready.Task.WaitAsync(cancellationToken);
            if (entry.Client is not { HasCodeActions: true } client || !entry.Opened.Contains(document))
            {
                continue;
            }

            changes ??= 0;
            var version = document.Version;
            var actions = await client.CodeActionsAsync(document, 0, document.Length, [], cancellationToken, "source.fixAll");
            if (document.Version != version)
            {
                break; // typed meanwhile
            }

            foreach (var action in actions?.Where(a => a.Kind?.StartsWith("source.fixAll", StringComparison.Ordinal) == true).ToList() ?? [])
            {
                version = document.Version;
                if (await RunCodeActionAsync(new CodeActionInfo(action.Title, action.Kind, action.IsPreferred, new ActionToken(client, action)), cancellationToken) is { } error)
                {
                    throw new LanguageFeatureException(error);
                }

                changes += document.Version != version ? 1 : 0;
            }
        }

        return changes;
    }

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
        // The diagnostics on the lines of the range: quick fixes are offered for them.
        var (startLine, _) = document.GetPosition(start);
        var (endLine, _) = document.GetPosition(end);
        var answers = await AskAllAsync(document, ClientForAsync(document, cancellationToken),
            async (c, token) => c.HasCodeActions ? await c.CodeActionsAsync(document, start, end, DiagnosticsOf(c), token) : null,
            AskedGrace, cancellationToken);
        return answers.Count == 0
            ? null
            : answers.SelectMany(a => a.Answer.Select(action =>
                new CodeActionInfo(action.Title, action.Kind, action.IsPreferred, new ActionToken(a.Client, action), action.Disabled))).ToList();

        // Each server gets back only its own.
        List<JsonElement> DiagnosticsOf(LspClient client) =>
            EntriesOf(document).FirstOrDefault(e => e.Client == client)?.Diagnostics.TryGetValue(document, out var list) == true
                ? list.Where(d => d.StartLine <= endLine && d.EndLine >= startLine && d.Raw.ValueKind == JsonValueKind.Object)
                    .Select(d => d.Raw).ToList()
                : new List<JsonElement>();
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

    public async Task<IReadOnlyList<SemanticToken>?> GetSemanticTokensAsync(IEditorDocument document, CancellationToken cancellationToken) =>
        (await ClientForAsync(document, cancellationToken)) is { } client ? await client.SemanticTokensAsync(document, cancellationToken) : null;

    public async Task<IReadOnlyList<InlayHint>?> GetInlayHintsAsync(IEditorDocument document, int start, int end, CancellationToken cancellationToken) =>
        (await ClientForAsync(document, cancellationToken)) is { } client ? await client.InlayHintsAsync(document, start, end, cancellationToken) : null;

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
