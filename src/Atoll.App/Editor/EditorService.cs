using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Atoll.Core.Editing;
using Atoll.App.Common;
using Atoll.Sdk;

namespace Atoll.App.Editor;

/// <summary>The editor for plugins (<see cref="IEditorService"/>); the main window reports opened, closed and active files.</summary>
public sealed class EditorService : IEditorService
{
    private readonly List<EditorDocument> _open = new();
    private readonly List<ICodeCompletionProvider> _completionProviders = new();
    private readonly List<IHoverProvider> _hoverProviders = new();
    private readonly List<ISignatureHelpProvider> _signatureProviders = new();
    private readonly List<IDefinitionProvider> _definitionProviders = new();

    public IReadOnlyList<IEditorDocument> OpenDocuments => _open;

    public IEditorDocument? Active { get; private set; }

    public event Action<IEditorDocument>? DocumentOpened;
    public event Action<IEditorDocument>? DocumentClosed;
    public event Action? ActiveChanged;

    /// <summary>Plugin errors in event handlers (shown in the status bar).</summary>
    public event Action<Exception>? Error;

    public IReadOnlyList<ICodeCompletionProvider> CompletionProviders => _completionProviders;

    public IDisposable AddCompletionProvider(ICodeCompletionProvider provider)
    {
        _completionProviders.Add(provider);
        return new ActionDisposable(() => _completionProviders.Remove(provider));
    }

    public IReadOnlyList<IHoverProvider> HoverProviders => _hoverProviders;

    public IReadOnlyList<ISignatureHelpProvider> SignatureHelpProviders => _signatureProviders;

    public IReadOnlyList<IDefinitionProvider> DefinitionProviders => _definitionProviders;

    public IDisposable AddHoverProvider(IHoverProvider provider) => Add(_hoverProviders, provider);

    /// <summary>A hover provider asked before the plugins' ones (the debugger's values during a pause).</summary>
    public IDisposable AddFirstHoverProvider(IHoverProvider provider)
    {
        _hoverProviders.Insert(0, provider);
        return new ActionDisposable(() => _hoverProviders.Remove(provider));
    }

    public IDisposable AddSignatureHelpProvider(ISignatureHelpProvider provider) => Add(_signatureProviders, provider);

    public IDisposable AddDefinitionProvider(IDefinitionProvider provider) => Add(_definitionProviders, provider);

    private readonly List<ILanguageFeatures> _languageFeatures = new();

    public IReadOnlyList<ILanguageFeatures> LanguageFeatures => _languageFeatures;

    public IDisposable AddLanguageFeatures(ILanguageFeatures features) => Add(_languageFeatures, features);

    /// <summary>Raised by <see cref="LanguageFeaturesChanged(IEditorDocument)"/>; the main window refreshes the active document.</summary>
    public event Action<IEditorDocument>? FeaturesChanged;

    public void LanguageFeaturesChanged(IEditorDocument document) => FeaturesChanged?.Invoke(document);

    /// <summary>Applies workspace edits; set by the main window (it owns the tabs).</summary>
    public Func<WorkspaceEdit, Task<int>>? EditApplier { get; set; }

    public Task<int> ApplyEditAsync(WorkspaceEdit edit) =>
        EditApplier?.Invoke(edit) ?? Task.FromResult(0);

    /// <summary>
    /// Asks the providers in order and returns the first answer that is not null (a provider
    /// without a server for the document returns null). A failing provider is reported and skipped,
    /// except for <see cref="LanguageFeatureException"/>, which is the server's answer for the user.
    /// </summary>
    public async Task<T?> AskAsync<T>(Func<ILanguageFeatures, Task<T?>> ask) where T : class
    {
        foreach (var features in _languageFeatures.ToArray())
        {
            try
            {
                if (await ask(features) is { } result)
                {
                    return result;
                }
            }
            catch (LanguageFeatureException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                ReportError(ex);
            }
        }

        return null;
    }

    /// <summary>What every provider wants changed when a file moves, together: a project may mix languages.</summary>
    public async Task<IReadOnlyList<FileTextEdit>> MoveEditsAsync(string from, string to, System.Threading.CancellationToken cancellationToken)
    {
        var edits = new List<FileTextEdit>();
        foreach (var features in _languageFeatures.ToArray())
        {
            try
            {
                if (await features.GetMoveEditsAsync(from, to, cancellationToken) is { } edit)
                {
                    edits.AddRange(edit.Edits);
                }
            }
            catch (OperationCanceledException)
            {
                // Too slow: the file moves without it.
            }
            catch (Exception ex)
            {
                ReportError(ex);
            }
        }

        return edits;
    }

    private static IDisposable Add<T>(List<T> list, T provider)
    {
        list.Add(provider);
        return new ActionDisposable(() => list.Remove(provider));
    }

    /// <summary>Reports an exception from a plugin (a provider failed) without breaking the editor.</summary>
    public void ReportError(Exception ex) => Error?.Invoke(ex);

    /// <summary>Colors code snippets; set by the main window (the editor's highlighter).</summary>
    public Func<string, string?, IReadOnlyList<IReadOnlyList<CodeRun>>?>? Colorizer { get; set; }

    public IReadOnlyList<IReadOnlyList<CodeRun>>? Colorize(string code, string? language) =>
        Colorizer?.Invoke(code, language);

    public void SetDiagnostics(IEditorDocument document, string source, IReadOnlyList<EditorDiagnostic> diagnostics)
    {
        if (document is EditorDocument editorDocument && _open.Contains(editorDocument))
        {
            editorDocument.SetDiagnostics(source, diagnostics);
        }
    }

    public void SetLineChanges(IEditorDocument document, string source, IReadOnlyList<LineChange> changes)
    {
        if (document is EditorDocument editorDocument && _open.Contains(editorDocument))
        {
            editorDocument.SetLineChanges(source, changes);
        }
    }

    public void SetLineAnnotations(IEditorDocument document, LineAnnotations? annotations)
    {
        if (document is EditorDocument editorDocument && _open.Contains(editorDocument))
        {
            editorDocument.SetAnnotations(annotations);
        }
    }

    public LineAnnotations? GetLineAnnotations(IEditorDocument document) => (document as EditorDocument)?.Annotations;

    public void SetLineHighlights(IEditorDocument document, string source, IReadOnlyList<LineHighlight> highlights)
    {
        if (document is EditorDocument editorDocument && _open.Contains(editorDocument))
        {
            editorDocument.SetLineHighlights(source, highlights);
        }
    }

    public void SetLineActions(IEditorDocument document, string source, IReadOnlyList<LineActions> actions)
    {
        if (document is EditorDocument editorDocument && _open.Contains(editorDocument))
        {
            editorDocument.SetLineActions(source, actions);
        }
    }

    public void NotifyOpened(EditorDocument document)
    {
        _open.Add(document);
        Raise(DocumentOpened, document);
    }

    public void NotifyClosed(EditorDocument document)
    {
        _open.Remove(document);
        if (ReferenceEquals(Active, document))
        {
            SetActive(null);
        }

        Raise(DocumentClosed, document);
        document.Detach();
    }

    public void SetActive(EditorDocument? document)
    {
        if (ReferenceEquals(Active, document))
        {
            return;
        }

        Active = document;
        if (ActiveChanged is { } handler)
        {
            foreach (var single in handler.GetInvocationList())
            {
                try
                {
                    ((Action)single)();
                }
                catch (Exception ex)
                {
                    Error?.Invoke(ex);
                }
            }
        }
    }

    private void Raise(Action<IEditorDocument>? handler, IEditorDocument document)
    {
        if (handler is null)
        {
            return;
        }

        foreach (var single in handler.GetInvocationList())
        {
            try
            {
                ((Action<IEditorDocument>)single)(document);
            }
            catch (Exception ex)
            {
                Error?.Invoke(ex);
            }
        }
    }
}
