using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit.Rendering;
using Atoll.Sdk.UI;
using Atoll.App.Editor;
using Atoll.App.Palette;
using Atoll.App.Workspace;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Language features around the code: hover (<see cref="HoverController"/>), parameter hints
/// (<see cref="SignatureHelpController"/>), go to definition (F12, Ctrl+click) and the history of
/// jumps (Alt+← back, Alt+→ forward).
/// </summary>
public partial class MainWindow
{
    private const int MaxNavigationHistory = 50;

    private readonly List<NavigationPoint> _navigationBack = new();
    private readonly List<NavigationPoint> _navigationForward = new();
    private CancellationTokenSource? _definitionRequest;

    /// <summary>A place to come back to: a file and the caret in it.</summary>
    private readonly record struct NavigationPoint(string Path, int Offset);

    private void InitNavigation()
    {
        MarkdownView.Colorizer = (code, language) => _highlighter.Colorize(code, language);
        _editorService.Colorizer = MarkdownView.Colorizer;

        Command("nav.definition", L.T("command.nav.definition", "Go to Definition"), "F12", () => _ = GoToDefinitionAsync(Editor.CaretOffset));
        Command("nav.back", L.T("command.nav.back", "Go Back (to the previous place in the code)"), "Alt+Left", () => _ = NavigateHistoryAsync(back: true));
        Command("nav.forward", L.T("command.nav.forward", "Go Forward"), "Alt+Right", () => _ = NavigateHistoryAsync(back: false));
        Command("editor.parameterHints", L.T("command.editor.parameterHints", "Parameter Hints"), "Ctrl+Shift+Space", () => _signatureController.Trigger());
    }

    /// <summary>The active tab changed: hover and hints belong to the previous file.</summary>
    private void HideCodePopups()
    {
        _hoverController.Hide();
        _signatureController.Hide();
    }

    private void OnEditorPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var textView = Editor.TextArea.TextView;
        var point = e.GetCurrentPoint(textView);
        if (e.KeyModifiers != KeyModifiers.Control || !point.Properties.IsLeftButtonPressed || e.ClickCount != 1
            || Editor.Document is not { } document
            || textView.GetPositionFloor(point.Position + textView.ScrollOffset) is not { } position)
        {
            return;
        }

        var offset = document.GetOffset(position.Location);
        if (offset >= document.TextLength || char.IsWhiteSpace(document.GetCharAt(offset)))
        {
            return;
        }

        e.Handled = true;
        Editor.CaretOffset = offset;
        _ = GoToDefinitionAsync(offset);
    }

    // ---------- Go to definition ----------

    private async Task GoToDefinitionAsync(int offset)
    {
        if (_active is not { Kind: TabKind.File, EditorDocument: { } document } tab)
        {
            return;
        }

        if (_editorService.DefinitionProviders.Count == 0)
        {
            StatusText.Text = L.T("nav.noLanguagePlugins", "Go to definition: no language plugins");
            return;
        }

        _definitionRequest?.Cancel();
        var cts = _definitionRequest = new CancellationTokenSource();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        StatusText.Text = L.T("nav.searching", "Looking for the definition…");

        IReadOnlyList<SourceLocation> locations = Array.Empty<SourceLocation>();
        foreach (var provider in _editorService.DefinitionProviders.ToList())
        {
            try
            {
                locations = await provider.GetDefinitionsAsync(document, offset, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _editorService.ReportError(ex);
            }

            if (cts.IsCancellationRequested)
            {
                return;
            }

            if (locations.Count > 0)
            {
                break;
            }
        }

        if (!ReferenceEquals(_active, tab))
        {
            return;
        }

        var distinct = locations
            .GroupBy(l => (Path.GetFullPath(l.FilePath).ToLowerInvariant(), l.StartLine, l.StartCharacter))
            .Select(g => g.First())
            .ToList();
        if (distinct.Count == 0)
        {
            StatusText.Text = L.T("nav.notFound", "Definition not found ({0}) · {1} ms", tab.LanguageName, clock.ElapsedMilliseconds);
            return;
        }

        StatusText.Text = L.T("nav.found", "Definition found · {0} ms", clock.ElapsedMilliseconds);
        if (distinct.Count == 1)
        {
            await NavigateToAsync(distinct[0]);
            return;
        }

        var items = new List<PaletteItem>();
        foreach (var location in distinct)
        {
            var preview = await Task.Run(() => ReadLine(location.FilePath, location.StartLine));
            var where = _tree.RootPath is { } root && location.FilePath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? Path.GetRelativePath(root, location.FilePath)
                : location.FilePath;
            var target = location;
            items.Add(new PaletteItem($"{Path.GetFileName(location.FilePath)}:{location.StartLine + 1}  {preview}", where, null,
                FileIcons.For(location.FilePath), () => _ = NavigateToAsync(target)));
        }

        OpenPaletteList(items, L.T("nav.definitions", "Definitions: {0} · ↑↓ Enter Esc", distinct.Count));
    }

    private static string ReadLine(string path, int line)
    {
        try
        {
            var text = File.ReadLines(path).Skip(line).FirstOrDefault()?.Trim() ?? "";
            return text.Length > 100 ? text[..100] + "…" : text;
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>Jumps to a definition, remembering where we were (Alt+← comes back).</summary>
    private async Task NavigateToAsync(SourceLocation location)
    {
        if (CurrentPoint() is { } here)
        {
            Remember(_navigationBack, here);
            _navigationForward.Clear();
        }

        await ShowAsync(location.FilePath, document =>
        {
            var start = OffsetOf(document, location.StartLine, location.StartCharacter);
            var end = OffsetOf(document, location.EndLine, location.EndCharacter);
            return (start, Math.Max(start, end));
        });
    }

    private async Task NavigateHistoryAsync(bool back)
    {
        var from = back ? _navigationBack : _navigationForward;
        var to = back ? _navigationForward : _navigationBack;
        if (from.Count == 0)
        {
            StatusText.Text = back ? L.T("nav.noBack", "Nowhere to go back") : L.T("nav.noForward", "Nowhere to go forward");
            return;
        }

        var target = from[^1];
        from.RemoveAt(from.Count - 1);
        if (CurrentPoint() is { } here)
        {
            Remember(to, here);
        }

        await ShowAsync(target.Path, document =>
        {
            var offset = Math.Clamp(target.Offset, 0, document.TextLength);
            return (offset, offset);
        });
    }

    private NavigationPoint? CurrentPoint() =>
        _active is { Kind: TabKind.File, FilePath: { } path } ? new NavigationPoint(path, Editor.CaretOffset) : null;

    private static void Remember(List<NavigationPoint> list, NavigationPoint point)
    {
        if (list.Count > 0 && list[^1] == point)
        {
            return;
        }

        list.Add(point);
        if (list.Count > MaxNavigationHistory)
        {
            list.RemoveAt(0);
        }
    }

    /// <summary>Opens the file (or uses its tab), selects the range and scrolls it to the middle of the editor.</summary>
    private async Task ShowAsync(string path, Func<AvaloniaEdit.Document.TextDocument, (int Start, int End)> range)
    {
        var justOpened = false;
        if (!string.Equals(_active?.FilePath, path, StringComparison.OrdinalIgnoreCase))
        {
            justOpened = true;
            await OpenFileAsync(path, activate: true);
            if (!string.Equals(_active?.FilePath, path, StringComparison.OrdinalIgnoreCase))
            {
                return; // could not open it; OpenFileAsync said why
            }
        }

        var document = Editor.Document;
        var (start, end) = range(document);
        Editor.Select(start, end - start);
        Editor.CaretOffset = start;
        var location = document.GetLocation(start);
        void Scroll() => Editor.ScrollTo(location.Line, location.Column, VisualYPosition.LineMiddle, Editor.TextArea.TextView.Bounds.Height / 2, 0.3);
        Scroll();
        if (justOpened)
        {
            // The editor may have only just become visible (the empty-window hint was shown): it has no
            // height yet, and the scroll above went nowhere. Again once it is laid out.
            Avalonia.Threading.Dispatcher.UIThread.Post(Scroll, Avalonia.Threading.DispatcherPriority.Loaded);
        }

        Editor.Focus();
    }

    private static int OffsetOf(AvaloniaEdit.Document.TextDocument document, int line, int character)
    {
        var documentLine = document.GetLineByNumber(Math.Clamp(line + 1, 1, document.LineCount));
        return documentLine.Offset + Math.Clamp(character, 0, documentLine.Length);
    }
}
