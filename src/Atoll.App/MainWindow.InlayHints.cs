using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia.Media;
using Avalonia.Threading;
using Atoll.App.Editor;
using Atoll.Core.Editing;
using Atoll.Core.Settings;
using Atoll.Sdk;

namespace Atoll.App;

/// <summary>
/// Hints inside the code (names of parameters, types) from the language server: asked for the lines on the screen and
/// some around, when a file is shown, after a pause in typing or scrolling, and when the server knows more.
/// </summary>
public partial class MainWindow
{
    /// <summary>Lines asked for above and below the ones on the screen.</summary>
    private const int HintMargin = 60;

    private DispatcherTimer _hintScroll = null!;
    private CancellationTokenSource? _hintRequest;

    private bool HintsOn => EditorPrefs.ParameterHints != ParameterHints.Off || EditorPrefs.TypeHints;

    internal IEnumerable<string> InlayHintsForTests => _view.InlayHints.LabelsForTests;

    private void InitInlayHints()
    {
        _hintScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _hintScroll.Tick += (_, _) =>
        {
            _hintScroll.Stop();
            RefreshInlayHints(onlyNewLines: true);
        };
    }

    /// <summary>The focused half shows another file, or the settings changed.</summary>
    private void ShowInlayHints()
    {
        var tab = _active is { Kind: TabKind.File, IsLarge: false, Document: not null } file && HintsOn ? file : null;
        _view.InlayHints.Show(tab is null ? null : tab.InlayHints ??= new InlayHintStore(tab.Document!));
        RefreshInlayHints();
    }

    private (int First, int Last)? LinesOnScreen()
    {
        var view = Editor.TextArea.TextView;
        return view is { VisualLinesValid: true, VisualLines: { Count: > 0 } lines }
            ? (lines[0].FirstDocumentLine.LineNumber, lines[^1].LastDocumentLine.LineNumber) : null;
    }

    /// <param name="onlyNewLines">After scrolling: nothing to ask while the lines on the screen were asked about.</param>
    private async void RefreshInlayHints(bool onlyNewLines = false)
    {
        if (!HintsOn || _active is not { Kind: TabKind.File, IsLarge: false, InlayHints: { } store, Document: { } text } tab
            || tab.EditorDocument is not { } document)
        {
            return;
        }

        if (LinesOnScreen() is not { } screen)
        {
            _hintScroll.Stop();
            _hintScroll.Start(); // not laid out yet
            return;
        }

        var version = document.Version;
        if (onlyNewLines && store.Asked.Version == version && store.Asked.First <= screen.First && store.Asked.Last >= screen.Last)
        {
            return;
        }

        var first = Math.Max(1, screen.First - HintMargin);
        var last = Math.Min(text.LineCount, screen.Last + HintMargin);
        store.Asked = (first, last, version);
        _hintRequest?.Cancel();
        var cts = _hintRequest = new CancellationTokenSource(FeatureTimeout);
        var view = _view.InlayHints;
        try
        {
            var hints = await _editorService.AskAsync(f => f.GetInlayHintsAsync(document,
                text.GetLineByNumber(first).Offset, text.GetLineByNumber(last).EndOffset, cts.Token));
            if (hints is not null && !cts.IsCancellationRequested && document.Version == version)
            {
                view.Replace(store, Shown(hints, text));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or LanguageFeatureException)
        {
            if (ReferenceEquals(_hintRequest, cts))
            {
                store.Asked = (0, -1, -1); // again after the next edit or scroll
            }
        }
    }

    /// <summary>What the settings let through; several hints at one place are drawn as one.</summary>
    private List<(int, int, ShownHint)> Shown(IReadOnlyList<InlayHint> hints, AvaloniaEdit.Document.TextDocument text)
    {
        var shown = new List<(int Start, int Length, ShownHint Hint)>();
        foreach (var hint in hints.Where(h => h.Offset >= 0 && h.Offset <= text.TextLength).OrderBy(h => h.Offset))
        {
            var wanted = hint.Kind == InlayHintKind.Parameter
                ? InlayHints.ShowsParameter(EditorPrefs.ParameterHints, text.GetText(hint.Offset, Math.Min(12, text.TextLength - hint.Offset)))
                : EditorPrefs.TypeHints;
            var label = InlayHints.Shorten(hint.Label);
            if (!wanted || label.Length == 0)
            {
                continue;
            }

            if (shown.Count > 0 && shown[^1] is var (start, _, before) && start == hint.Offset)
            {
                shown[^1] = (start, 0, new ShownHint($"{before.Label} {label}", before.Before, hint.PaddingRight));
            }
            else
            {
                shown.Add((hint.Offset, 0, new ShownHint(label, hint.PaddingLeft, hint.PaddingRight)));
            }
        }

        return shown;
    }

    private void ApplyInlayHintBrushes(Theme.DerivedPalette palette)
    {
        _view.InlayHints.Foreground = new SolidColorBrush(palette.TextMuted);
        _view.InlayHints.Background = new SolidColorBrush(palette.Surface2, 0.8);
    }
}
