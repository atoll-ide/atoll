using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Avalonia.Threading;
using Atoll.App.Editor;
using Atoll.Sdk;

namespace Atoll.App;

/// <summary>
/// Colors of names from the language server: asked for when a file is shown, after a pause in typing and when the
/// server knows more. Until the answer comes, and without a server, the grammar's colors (or the last answer,
/// moved along with the edits) stay: nothing blinks.
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan SemanticPause = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan LongestSemanticPause = TimeSpan.FromSeconds(3);

    private DispatcherTimer _semanticIdle = null!;
    private readonly Dictionary<IEditorDocument, CancellationTokenSource> _semanticRequests = new();

    internal AvaloniaEdit.TextEditor EditorForTests => Editor;

    internal Core.Settings.EditorSettings EditorPrefsForTests => EditorPrefs;

    internal void ApplyEditorSettingsForTests() => ApplyEditorSettings();

    private void InitSemanticColors()
    {
        _semanticIdle = new DispatcherTimer { Interval = SemanticPause };
        _semanticIdle.Tick += (_, _) =>
        {
            _semanticIdle.Stop();
            if (_active?.EditorDocument is { } document)
            {
                RefreshSemantics(document);
                RefreshInlayHints();
            }
        };
    }

    /// <summary>The focused half shows another file, or the setting or the theme changed.</summary>
    private void ShowSemantics()
    {
        var tab = _active is { Kind: TabKind.File, IsLarge: false } file ? file : null;
        _highlighter.ShowSemantics(tab?.EditorDocument, EditorPrefs.SemanticColors);
        if (tab?.EditorDocument is { } document)
        {
            RefreshSemantics(document);
        }
    }

    /// <summary>Asks again about a file, if a half shows it.</summary>
    private async void RefreshSemantics(IEditorDocument asked)
    {
        if (!EditorPrefs.SemanticColors || asked is not EditorDocument document
            || !_groups.Any(g => g.Active is { Kind: TabKind.File, IsLarge: false } tab && ReferenceEquals(tab.EditorDocument, document)))
        {
            return;
        }

        if (_semanticRequests.Remove(document, out var previous))
        {
            previous.Cancel();
        }

        var cts = _semanticRequests[document] = new CancellationTokenSource(FeatureTimeout);
        var version = document.Version;
        var watch = Stopwatch.StartNew();
        try
        {
            var tokens = await _editorService.AskAsync(f => f.GetSemanticTokensAsync(document, cts.Token));
            // Changed meanwhile: the pause after that edit asks again.
            if (tokens is not null && !cts.IsCancellationRequested && document.Version == version)
            {
                document.SetSemanticTokens(tokens);
            }

            // A server that needs long for this file is asked less often.
            var pause = watch.Elapsed * 3;
            _semanticIdle.Interval = pause < SemanticPause ? SemanticPause : pause > LongestSemanticPause ? LongestSemanticPause : pause;
        }
        catch (Exception ex) when (ex is OperationCanceledException or LanguageFeatureException)
        {
            // Again after the next edit.
        }
        finally
        {
            if (_semanticRequests.TryGetValue(document, out var current) && ReferenceEquals(current, cts))
            {
                _semanticRequests.Remove(document);
            }
        }
    }
}
