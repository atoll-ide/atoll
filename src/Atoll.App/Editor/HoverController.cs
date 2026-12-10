using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Atoll.Sdk.UI;
using Atoll.Core.Editing;
using Atoll.Sdk;

namespace Atoll.App.Editor;

/// <summary>
/// The hover: when the mouse rests over code, the problems there and what the language plugins say
/// about it (type, documentation) appear in an island above the line. It stays while the mouse is over
/// the same symbol or moves into the island (to read or select text), and goes away on typing,
/// scrolling, clicking or when the mouse leaves.
/// </summary>
public sealed class HoverController
{
    private static readonly TimeSpan ShowDelay = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan HideDelay = TimeSpan.FromMilliseconds(250);

    private readonly TextEditor _editor;
    private readonly Popup _popup;
    private readonly Border _border;
    private readonly StackPanel _content;
    private readonly EditorService _service;
    private readonly Func<EditorDocument?> _document;
    private readonly DispatcherTimer _showTimer;
    private readonly DispatcherTimer _hideTimer;
    private CancellationTokenSource? _request;
    private Point _pointer;
    private Point? _windowPointer;
    private (int Start, int End)? _shownRange;
    private bool _pointerInPopup;

    public HoverController(TextEditor editor, Popup popup, Border border, StackPanel content, EditorService service,
        Func<EditorDocument?> document)
    {
        _editor = editor;
        _popup = popup;
        _border = border;
        _content = content;
        _service = service;
        _document = document;

        _showTimer = new DispatcherTimer { Interval = ShowDelay };
        _showTimer.Tick += (_, _) =>
        {
            _showTimer.Stop();
            _ = ShowAsync(_pointer);
        };
        _hideTimer = new DispatcherTimer { Interval = HideDelay };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (!_pointerInPopup)
            {
                Hide();
            }
        };

        var textView = editor.TextArea.TextView;
        textView.PointerMoved += OnPointerMoved;
        textView.PointerExited += (_, _) =>
        {
            _showTimer.Stop();
            if (_popup.IsOpen)
            {
                _hideTimer.Start();
            }
        };
        textView.ScrollOffsetChanged += (_, _) => Hide();
        editor.TextArea.AddHandler(InputElement.PointerPressedEvent, (_, _) => Hide(), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        editor.TextArea.AddHandler(InputElement.KeyDownEvent, (_, _) => Hide(), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        editor.DocumentChanged += (_, _) => Hide();

        border.PointerEntered += (_, _) =>
        {
            _pointerInPopup = true;
            _hideTimer.Stop();
        };
        border.PointerExited += (_, _) =>
        {
            _pointerInPopup = false;
            _hideTimer.Start();
        };
    }

    /// <summary>Last time from asking the providers to showing the island, for the status bar or logs.</summary>
    public event Action<long>? Shown;

    public bool IsOpen => _popup.IsOpen;

    public void Hide()
    {
        _showTimer.Stop();
        _hideTimer.Stop();
        _request?.Cancel();
        _request = null;
        _shownRange = null;
        _pointerInPopup = false;
        _popup.IsOpen = false;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var textView = _editor.TextArea.TextView;

        // Avalonia also reports a move when the text under a still mouse changes (typing, Esc):
        // only a real move of the mouse may bring the hover (back).
        var windowPoint = e.GetPosition(null);
        if (windowPoint == _windowPointer)
        {
            return;
        }

        _windowPointer = windowPoint;
        _pointer = e.GetPosition(textView);

        if (_popup.IsOpen && _shownRange is { } range && OffsetAt(_pointer) is { } offset
            && offset >= range.Start && offset <= range.End)
        {
            _hideTimer.Stop(); // still over the same symbol
            return;
        }

        if (_popup.IsOpen)
        {
            _hideTimer.Start(); // give the mouse time to reach the island
        }

        _request?.Cancel();
        _showTimer.Stop();
        if (e.GetCurrentPoint(textView).Properties.IsLeftButtonPressed)
        {
            return; // selecting text
        }

        _showTimer.Start();
    }

    /// <summary>The offset of the character under a point of the text view, or null over empty space.</summary>
    private int? OffsetAt(Point point)
    {
        var textView = _editor.TextArea.TextView;
        if (_editor.Document is not { } document || !textView.VisualLinesValid
            || textView.GetPositionFloor(point + textView.ScrollOffset) is not { } position)
        {
            return null;
        }

        var line = document.GetLineByNumber(position.Line);
        var offset = document.GetOffset(position.Location);
        if (offset >= line.EndOffset)
        {
            return null; // past the end of the line
        }

        // GetPositionFloor gives the character the point is in; make sure the point is not right of the text.
        var next = textView.GetVisualPosition(new TextViewPosition(document.GetLocation(offset + 1)), VisualYPosition.LineMiddle);
        return point.X + textView.ScrollOffset.X <= next.X + 1 ? offset : null;
    }

    private async Task ShowAsync(Point point)
    {
        if (_document() is not { } document || _editor.Document is not { } textDocument || OffsetAt(point) is not { } offset)
        {
            return;
        }

        var clock = Stopwatch.StartNew();
        _request?.Cancel();
        var cts = _request = new CancellationTokenSource();

        var problems = document.Diagnostics.FindSegmentsContaining(offset).OrderBy(d => d.Severity).ToList();
        var word = WordRange(textDocument, offset);

        EditorHover? hover = null;
        if (!char.IsWhiteSpace(textDocument.GetCharAt(offset)))
        {
            foreach (var provider in _service.HoverProviders.ToList())
            {
                try
                {
                    hover = await provider.GetHoverAsync(document, offset, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _service.ReportError(ex);
                }

                if (cts.IsCancellationRequested)
                {
                    return;
                }

                if (hover is not null)
                {
                    break;
                }
            }
        }

        if (cts.IsCancellationRequested || !ReferenceEquals(_editor.Document, textDocument) || (hover is null && problems.Count == 0))
        {
            return;
        }

        _content.Children.Clear();
        foreach (var problem in problems)
        {
            _content.Children.Add(ProblemLine(problem));
        }

        if (hover is not null)
        {
            if (problems.Count > 0)
            {
                _content.Children.Add(MarkdownView.Rule(_border));
            }

            MarkdownView.AddBlocks(_content, HoverMarkdown.Parse(hover.Markdown), _border, document.LanguageId);
        }

        var start = Math.Min(hover?.StartOffset ?? word.Start, problems.Count > 0 ? problems.Min(p => p.StartOffset) : int.MaxValue);
        var end = Math.Max(hover?.EndOffset ?? word.End, problems.Count > 0 ? problems.Max(p => p.EndOffset) : int.MinValue);
        _shownRange = (Math.Min(start, offset), Math.Max(end, offset));
        Place(hover?.StartOffset ?? word.Start);
        Shown?.Invoke(clock.ElapsedMilliseconds);
    }

    private Control ProblemLine(DiagnosticSegment problem)
    {
        var (icon, color) = problem.Severity switch
        {
            DiagnosticSeverity.Error => (Atoll.Sdk.UI.Icons.Error, "#F14C4C"),
            DiagnosticSeverity.Warning => (Atoll.Sdk.UI.Icons.Warning, "#D7A21E"),
            DiagnosticSeverity.Information => (Atoll.Sdk.UI.Icons.Info, "#3794FF"),
            _ => (Atoll.Sdk.UI.Icons.Info, "#8A8F98"),
        };

        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        var inlines = text.Inlines ??= new InlineCollection();
        // Compiler messages may carry the code line and a "^~~~" marker below it (shader server):
        // those lines in the editor font, as code. (The marker still lands a few columns to the right:
        // the server's text is aligned, the cause is in how the wrapped block lays out the spaces.)
        var newline = problem.Message.IndexOf('\n');
        if (newline < 0)
        {
            inlines.Add(new Run(problem.Message));
        }
        else
        {
            inlines.Add(new Run(problem.Message[..newline].TrimEnd('\r')));
            inlines.Add(new Run("\n" + problem.Message[(newline + 1)..].Replace("\r", "").TrimEnd('\n'))
            {
                FontFamily = _editor.FontFamily,
            });
            inlines.Add(new LineBreak());
        }

        if (problem.Source is { Length: > 0 } source)
        {
            var code = problem.Code is { Length: > 0 } c ? $" {c}" : "";
            inlines.Add(new Run($"  {source}{code}") { Foreground = MarkdownView.Brush(_border, "Ide.TextMuted") });
        }

        // The severity as a drawn icon on the left of the text (the text wraps next to it, not under it).
        var line = new DockPanel();
        var mark = Atoll.Sdk.UI.Icons.View(icon, 13, new SolidColorBrush(Color.Parse(color)));
        mark.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        mark.Margin = new Thickness(0, 2, 8, 0);
        DockPanel.SetDock(mark, Dock.Left);
        line.Children.Add(mark);
        line.Children.Add(text);
        return line;
    }

    /// <summary>Above the line of <paramref name="anchorOffset"/> at its column, or below it near the top of the editor.</summary>
    private void Place(int anchorOffset)
    {
        var textView = _editor.TextArea.TextView;
        var location = _editor.Document.GetLocation(Math.Clamp(anchorOffset, 0, _editor.Document.TextLength));
        var top = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineTop) - textView.ScrollOffset;

        CodePopup.OpenAtLine(_popup, textView, top, 12);
    }

    private static (int Start, int End) WordRange(AvaloniaEdit.Document.TextDocument document, int offset)
    {
        static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

        var start = offset;
        var end = offset;
        while (start > 0 && IsWord(document.GetCharAt(start - 1)))
        {
            start--;
        }

        while (end < document.TextLength && IsWord(document.GetCharAt(end)))
        {
            end++;
        }

        return (start, Math.Max(end, offset + 1));
    }
}
