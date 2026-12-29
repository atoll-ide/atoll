using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Editing;

namespace Atoll.Sdk;

/// <summary>
/// The text editor as plugins see it: open files with their changes, the active one, and
/// extension points (completion now; hover, diagnostics and navigation come with LSP).
/// </summary>
public interface IEditorService
{
    /// <summary>Files open in tabs (diffs and other views are not included).</summary>
    IReadOnlyList<IEditorDocument> OpenDocuments { get; }

    /// <summary>The file in the active tab, or null.</summary>
    IEditorDocument? Active { get; }

    event Action<IEditorDocument>? DocumentOpened;
    event Action<IEditorDocument>? DocumentClosed;

    /// <summary>The active tab changed (to another file, or to something that is not a file).</summary>
    event Action? ActiveChanged;

    /// <summary>Adds a source of completion items. Dispose the result to remove it.</summary>
    IDisposable AddCompletionProvider(ICodeCompletionProvider provider);

    /// <summary>Adds a source of hover text (shown when the mouse rests over the code). Dispose to remove.</summary>
    IDisposable AddHoverProvider(IHoverProvider provider);

    /// <summary>Adds a source of parameter hints (shown while typing a call). Dispose to remove.</summary>
    IDisposable AddSignatureHelpProvider(ISignatureHelpProvider provider);

    /// <summary>Adds a source of "go to definition" targets (F12, Ctrl+click). Dispose to remove.</summary>
    IDisposable AddDefinitionProvider(IDefinitionProvider provider);

    /// <summary>Formatting, rename, references, symbols, quick fixes, folding... (see <see cref="ILanguageFeatures"/>).</summary>
    IDisposable AddLanguageFeatures(ILanguageFeatures features);

    /// <summary>
    /// A provider can now answer for this document (its language server has started): the IDE asks again
    /// for what it keeps (symbols, folding) instead of using what it got while there was no server.
    /// </summary>
    void LanguageFeaturesChanged(IEditorDocument document);

    /// <summary>
    /// Applies edits to files: open files change in their tabs (one undo step per file), closed ones
    /// are opened in background tabs with the changes unsaved, so nothing is written to disk without
    /// the user. Returns how many files changed.
    /// </summary>
    Task<int> ApplyEditAsync(WorkspaceEdit edit);

    /// <summary>
    /// Replaces the problems one source (e.g. "typescript") reports for a document. They are drawn as
    /// wavy underlines, follow the text while the user edits it, and show their message on hover.
    /// An empty list clears them.
    /// </summary>
    void SetDiagnostics(IEditorDocument document, string source, IReadOnlyList<EditorDiagnostic> diagnostics);

    /// <summary>
    /// Marks next to the line numbers (added, changed, deleted lines — for git, against the last commit).
    /// Replaces the marks of <paramref name="source"/>; an empty list removes them.
    /// </summary>
    void SetLineChanges(IEditorDocument document, string source, IReadOnlyList<LineChange> changes);

    /// <summary>Shows a column of notes left of the line numbers (blame), or hides it with null.</summary>
    void SetLineAnnotations(IEditorDocument document, LineAnnotations? annotations);

    /// <summary>The annotation column of a document, or null.</summary>
    LineAnnotations? GetLineAnnotations(IEditorDocument document);

    /// <summary>Colors whole lines (merge conflicts). Replaces the highlights of <paramref name="source"/>.</summary>
    void SetLineHighlights(IEditorDocument document, string source, IReadOnlyList<LineHighlight> highlights);

    /// <summary>Buttons at the ends of lines (merge conflicts). Replaces those of <paramref name="source"/>.</summary>
    void SetLineActions(IEditorDocument document, string source, IReadOnlyList<LineActions> actions);

    /// <summary>
    /// Colors a code snippet with the editor's grammars and theme (language id or a code fence name
    /// such as "ts", "py"): one list of runs per line. Null when the language is unknown, the snippet
    /// is very long or the theme is not ready; then show it in one color.
    /// </summary>
    IReadOnlyList<IReadOnlyList<CodeRun>>? Colorize(string code, string? language);
}

public enum DiagnosticSeverity
{
    Error = 1,
    Warning = 2,
    Information = 3,
    Hint = 4,
}

/// <summary>A problem in a document: an offset range, how bad it is and what is wrong.</summary>
public sealed record EditorDiagnostic(int StartOffset, int EndOffset, DiagnosticSeverity Severity, string Message, string? Code = null)
{
    /// <summary>Code that does nothing (an unused variable, unreachable lines): shown faded.</summary>
    public bool IsUnnecessary { get; init; }

    /// <summary>Something out of use: shown crossed out.</summary>
    public bool IsDeprecated { get; init; }
}

/// <summary>An open file. Read it on the UI thread.</summary>
public interface IEditorDocument
{
    string FilePath { get; }

    /// <summary>LSP / VS Code language id, see <see cref="LanguageIds"/>.</summary>
    string LanguageId { get; }

    /// <summary>Grows by one with every change (LSP document version).</summary>
    int Version { get; }

    int Length { get; }

    string GetText();

    string GetText(int offset, int length);

    /// <summary>Zero-based line and character of an offset (LSP positions are zero-based).</summary>
    (int Line, int Character) GetPosition(int offset);

    int GetOffset(int line, int character);

    /// <summary>Caret offset when this document is in the active tab; otherwise where it was left.</summary>
    int CaretOffset { get; }

    /// <summary>
    /// The selected text (start offset and length) where the document is shown, the half with focus first;
    /// an empty selection at the caret when nothing is selected or the document is not shown.
    /// </summary>
    (int Start, int Length) Selection => (CaretOffset, 0);

    /// <summary>After every edit, with where the replaced range was before the edit.</summary>
    event Action<IEditorDocument, DocumentChange>? Changed;
}

/// <summary>
/// One edit: <see cref="RemovedLength"/> characters at <see cref="Offset"/> were replaced with
/// <see cref="InsertedText"/>. Start/End are zero-based line/character of the replaced range
/// before the edit (what LSP incremental sync needs).
/// </summary>
public sealed record DocumentChange(
    int Offset,
    int RemovedLength,
    string InsertedText,
    int StartLine,
    int StartCharacter,
    int EndLine,
    int EndCharacter);

/// <summary>A source of completion items: words, snippets, a language server...</summary>
public interface ICodeCompletionProvider
{
    /// <summary>Characters that open the list right after they are typed (besides word characters), e.g. '.'.</summary>
    IReadOnlyCollection<char> TriggerCharacters { get; }

    /// <summary>
    /// Items for the position. The IDE filters and sorts them by the typed prefix itself, so a provider
    /// may return everything that fits the place. Called on the UI thread; do heavy work off it.
    /// </summary>
    Task<IReadOnlyList<CodeCompletionItem>> GetCompletionsAsync(CodeCompletionRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// A completion provider that can fill in an item's details (type, documentation) when the user
/// selects it, as LSP completionItem/resolve does: the list itself stays fast to build.
/// </summary>
public interface ICodeCompletionResolver
{
    /// <summary>The item with what was missing filled in, or the same item. Called on the UI thread.</summary>
    Task<CodeCompletionItem> ResolveAsync(CodeCompletionItem item, CancellationToken cancellationToken);
}

/// <param name="Offset">Caret offset.</param>
/// <param name="WordStart">Where the word being typed starts (the prefix is between it and the caret).</param>
/// <param name="TriggerCharacter">The trigger character just typed, or null.</param>
/// <param name="Explicit">The user asked for the list (Ctrl+Space).</param>
/// <param name="Context">
/// Language at the caret (HTML vs PHP in a .php file, JS in &lt;script&gt;...), comment or string,
/// from the syntax highlighting.
/// </param>
/// <param name="TextBeforeWord">Up to 3 characters right before the word, e.g. "." or "->" for member access.</param>
public sealed record CodeCompletionRequest(
    IEditorDocument Document,
    int Offset,
    int WordStart,
    string Prefix,
    char? TriggerCharacter,
    bool Explicit,
    ScopeContext Context,
    string TextBeforeWord);

// ---------- Hover, parameter hints, definitions ----------

/// <summary>What to show for the code under the mouse.</summary>
/// <param name="Markdown">Markdown text (fenced code blocks, `inline code`, **bold**); plain text works too.</param>
/// <param name="StartOffset">Start of the code the text is about (the hover stays while the mouse is over it), or null.</param>
public sealed record EditorHover(string Markdown, int? StartOffset = null, int? EndOffset = null);

public interface IHoverProvider
{
    /// <summary>Hover for an offset, or null when there is nothing to say. Called on the UI thread.</summary>
    Task<EditorHover?> GetHoverAsync(IEditorDocument document, int offset, CancellationToken cancellationToken);
}

/// <summary>A parameter of a signature: where its name is inside <see cref="SignatureInfo.Label"/>.</summary>
public sealed record ParameterInfo(int Start, int End, string? Documentation);

/// <summary>One overload: "fetch(input: string, init?: RequestInit): Promise&lt;Response&gt;".</summary>
/// <param name="ActiveParameter">Overrides <see cref="SignatureHelp.ActiveParameter"/> for this overload.</param>
public sealed record SignatureInfo(string Label, string? Documentation, IReadOnlyList<ParameterInfo> Parameters, int? ActiveParameter = null);

public sealed record SignatureHelp(IReadOnlyList<SignatureInfo> Signatures, int ActiveSignature, int ActiveParameter);

public interface ISignatureHelpProvider
{
    /// <summary>Characters that open the hint, e.g. '(' and ','.</summary>
    IReadOnlyCollection<char> TriggerCharacters { get; }

    /// <summary>Characters that update an open hint (besides the trigger ones), e.g. ')'.</summary>
    IReadOnlyCollection<char> RetriggerCharacters { get; }

    /// <summary>Parameter hints at an offset, or null when the caret is not inside a call.</summary>
    Task<SignatureHelp?> GetSignatureHelpAsync(IEditorDocument document, int offset, char? triggerCharacter, bool isRetrigger,
        CancellationToken cancellationToken);
}

/// <summary>A place in a file, zero-based line and character (UTF-16), as LSP gives it.</summary>
public sealed record SourceLocation(string FilePath, int StartLine, int StartCharacter, int EndLine, int EndCharacter);

public interface IDefinitionProvider
{
    /// <summary>Where the symbol at an offset is defined; empty when unknown.</summary>
    Task<IReadOnlyList<SourceLocation>> GetDefinitionsAsync(IEditorDocument document, int offset, CancellationToken cancellationToken);
}

/// <summary>A piece of a colored code snippet: text, its color ("#RRGGBB" or null for the default) and style.</summary>
public sealed record CodeRun(string Text, string? Color, bool Bold, bool Italic);

/// <summary>
/// A block of lines that share one note in the annotation column (for blame: one commit). Lines are
/// 0-based in the current text. <paramref name="Age"/> from 0 (newest) to 1 (oldest) tints the stripe.
/// </summary>
public sealed record LineAnnotation(int StartLine, int LineCount, string Text, string ToolTip, string? Key = null, double Age = 0);

/// <summary>The annotation column of a document: the notes and what a click on one does.</summary>
public sealed record LineAnnotations(IReadOnlyList<LineAnnotation> Items, Action<LineAnnotation>? Clicked = null);

/// <summary>How a highlighted block of lines is colored (the IDE picks the colors for the theme).</summary>
public enum LineHighlightKind
{
    /// <summary>"Ours" in a merge conflict (the current branch).</summary>
    Ours,

    /// <summary>"Theirs" in a merge conflict (the branch being merged).</summary>
    Theirs,

    /// <summary>The common base (diff3 conflicts).</summary>
    Base,

    /// <summary>A marker line (<c>&lt;&lt;&lt;&lt;&lt;&lt;&lt;</c>, <c>=======</c>…).</summary>
    Marker,
}

/// <summary>A background over whole lines, 0-based.</summary>
public sealed record LineHighlight(int StartLine, int LineCount, LineHighlightKind Kind);

/// <summary>A small button shown at the end of a line.</summary>
public sealed record LineActionButton(string Title, string ToolTip, Action Run);

/// <summary>Buttons at the end of a 0-based line (for a conflict: on its first marker line).</summary>
public sealed record LineActions(int Line, IReadOnlyList<LineActionButton> Buttons);
