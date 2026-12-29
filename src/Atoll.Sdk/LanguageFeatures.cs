using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Editing;

namespace Atoll.Sdk;

/// <summary>Indentation for formatting, from the file.</summary>
public sealed record FormattingOptions(int TabSize, bool InsertSpaces);

/// <summary>What a rename will change: the name's range in the document and the text to start from.</summary>
public sealed record RenameTarget(int StartOffset, int EndOffset, string Placeholder);

/// <summary>The language server refused (e.g. "this element cannot be renamed"); the message is for the user.</summary>
public sealed class LanguageFeatureException : Exception
{
    public LanguageFeatureException(string message) : base(message)
    {
    }
}

public enum NavigationKind
{
    /// <summary>All uses of the symbol (Shift+F12).</summary>
    References,

    /// <summary>Implementations of an interface or abstract member (Ctrl+F12).</summary>
    Implementation,

    /// <summary>The type of a variable or expression.</summary>
    TypeDefinition,
}

/// <summary>A quick fix or refactoring offered at a place; <see cref="Token"/> belongs to the provider.</summary>
public sealed record CodeActionInfo(string Title, string? Kind, bool IsPreferred, object Token, string? Disabled = null)
{
    public bool IsQuickFix => Kind?.StartsWith("quickfix", StringComparison.Ordinal) == true;
}

/// <summary>An occurrence of the symbol under the caret (written or read).</summary>
public sealed record HighlightRange(int StartOffset, int EndOffset, bool IsWrite);

/// <summary>What a name in the text is: a token type and modifiers of LSP ("parameter", "class" with "static").</summary>
public readonly record struct SemanticToken(int StartOffset, int EndOffset, string Type, IReadOnlyList<string> Modifiers);

public enum InlayHintKind
{
    /// <summary>Neither of the others: the value of an enum member, the name of a field.</summary>
    Other = 0,
    Type = 1,
    Parameter = 2,
}

/// <summary>A few words to show inside a line that are not in the text: the name of a parameter, a type left out.</summary>
public readonly record struct InlayHint(int Offset, string Label, InlayHintKind Kind, bool PaddingLeft, bool PaddingRight);

/// <summary>
/// Language features beyond completion and hover, as a language server provides them. Every method
/// returns null when the provider has nothing for this document (no server, or the server cannot do
/// it): the IDE then asks the next provider or uses its own fallback (folding by indentation). It may also ask
/// several providers and show what they gave together, so do not count on being the only one.
/// Called on the UI thread.
/// </summary>
public interface ILanguageFeatures
{
    /// <summary>Edits that format the document, or only the range (offsets) when given.</summary>
    Task<IReadOnlyList<FileTextEdit>?> FormatAsync(IEditorDocument document, (int Start, int End)? range, FormattingOptions options,
        CancellationToken cancellationToken);

    /// <summary>
    /// The name that a rename at <paramref name="offset"/> changes. Throws <see cref="LanguageFeatureException"/>
    /// when there is nothing to rename there.
    /// </summary>
    Task<RenameTarget?> PrepareRenameAsync(IEditorDocument document, int offset, CancellationToken cancellationToken);

    Task<WorkspaceEdit?> RenameAsync(IEditorDocument document, int offset, string newName, CancellationToken cancellationToken);

    Task<IReadOnlyList<SourceLocation>?> FindAsync(NavigationKind kind, IEditorDocument document, int offset,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<DocumentSymbolInfo>?> GetDocumentSymbolsAsync(IEditorDocument document, CancellationToken cancellationToken);

    /// <summary>Symbols of the whole project matching a query (from the servers of the open files).</summary>
    Task<IReadOnlyList<WorkspaceSymbolInfo>?> GetWorkspaceSymbolsAsync(string query, CancellationToken cancellationToken);

    /// <summary>Quick fixes and refactorings for a range (offsets; empty range = the caret).</summary>
    Task<IReadOnlyList<CodeActionInfo>?> GetCodeActionsAsync(IEditorDocument document, int start, int end,
        CancellationToken cancellationToken);

    /// <summary>
    /// Runs an action from <see cref="GetCodeActionsAsync"/>: its edits go through
    /// <see cref="IEditorService.ApplyEditAsync"/>. Returns an error for the user, or null.
    /// </summary>
    Task<string?> RunCodeActionAsync(CodeActionInfo action, CancellationToken cancellationToken);

    /// <summary>
    /// Makes every fix the project's linters can make by themselves in the document. Returns how many of them changed
    /// it, or null when no linter works with it.
    /// </summary>
    Task<int?> FixAllAsync(IEditorDocument document, CancellationToken cancellationToken) => Task.FromResult<int?>(null);

    Task<IReadOnlyList<FoldingRangeInfo>?> GetFoldingRangesAsync(IEditorDocument document, CancellationToken cancellationToken);

    /// <summary>Other occurrences of the symbol at the offset in the same document.</summary>
    Task<IReadOnlyList<HighlightRange>?> GetHighlightsAsync(IEditorDocument document, int offset, CancellationToken cancellationToken);

    /// <summary>What the names of the document are, in the order of the text; the IDE colors them over the grammar.</summary>
    Task<IReadOnlyList<SemanticToken>?> GetSemanticTokensAsync(IEditorDocument document, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SemanticToken>?>(null);

    /// <summary>Hints for a part of the document (offsets); give all there are, the user's settings choose among them.</summary>
    Task<IReadOnlyList<InlayHint>?> GetInlayHintsAsync(IEditorDocument document, int start, int end, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<InlayHint>?>(null);

    /// <summary>
    /// A file or a folder is about to get another path: the edits that keep the project working (imports). The files
    /// in them have the paths from before; the IDE applies them after the move.
    /// </summary>
    Task<WorkspaceEdit?> GetMoveEditsAsync(string from, string to, CancellationToken cancellationToken) => Task.FromResult<WorkspaceEdit?>(null);
}
