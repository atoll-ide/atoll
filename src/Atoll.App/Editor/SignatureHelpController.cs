using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Atoll.Sdk.UI;
using Atoll.Core.Editing;
using Atoll.Sdk;

namespace Atoll.App.Editor;

/// <summary>
/// Parameter hints: typing "(" or "," in a call shows its signature above the line with the current
/// parameter highlighted, and its documentation. While open, the hint follows edits and caret moves
/// (asking the plugins again), closes when the caret leaves the call, on Esc, or when the file changes.
/// Up/Down switch overloads. Ctrl+Shift+Space opens it by hand.
/// </summary>
public sealed class SignatureHelpController
{
    private static readonly TimeSpan UpdateDelay = TimeSpan.FromMilliseconds(120);

    private readonly TextEditor _editor;
    private readonly Popup _popup;
    private readonly StackPanel _content;
    private readonly EditorService _service;
    private readonly Func<EditorDocument?> _document;
    private readonly DispatcherTimer _updateTimer;
    private CancellationTokenSource? _request;
    private SignatureHelp? _help;
    private int _shownSignature;
    private int _placedLine = -1;

    public SignatureHelpController(TextEditor editor, Popup popup, StackPanel content, EditorService service,
        Func<EditorDocument?> document)
    {
        _editor = editor;
        _popup = popup;
        _content = content;
        _service = service;
        _document = document;

        _updateTimer = new DispatcherTimer { Interval = UpdateDelay };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Stop();
            _ = RequestAsync(null, isRetrigger: true);
        };

        // TextEntering, not TextEntered: the typing help inserts "()" itself and marks the input handled,
        // so TextEntered never comes for "(". The request is posted to run once the text is in.
        editor.TextArea.TextEntering += (_, e) =>
        {
            if (e.Text is { Length: 1 } text && !_editor.IsReadOnly)
            {
                Dispatcher.UIThread.Post(() => OnCharacterTyped(text[0]), DispatcherPriority.Background);
            }
        };
        editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (IsOpen)
            {
                _updateTimer.Stop();
                _updateTimer.Start();
            }
        };
        editor.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel); // with the completion list, see there
        editor.DocumentChanged += (_, _) => Hide();
    }

    public bool IsOpen => _popup.IsOpen;

    /// <summary>Ctrl+Shift+Space.</summary>
    public void Trigger() => _ = RequestAsync(null, isRetrigger: false);

    public void Hide()
    {
        _updateTimer.Stop();
        _request?.Cancel();
        _request = null;
        _help = null;
        _placedLine = -1;
        _popup.IsOpen = false;
    }

    private void OnCharacterTyped(char c)
    {
        var providers = _service.SignatureHelpProviders.ToList();
        if (providers.Any(p => p.TriggerCharacters.Contains(c)))
        {
            _updateTimer.Stop();
            _ = RequestAsync(c, isRetrigger: IsOpen);
        }
        else if (IsOpen && providers.Any(p => p.RetriggerCharacters.Contains(c)))
        {
            _updateTimer.Stop();
            _ = RequestAsync(c, isRetrigger: true);
        }
        // Other characters: the caret moved, the update timer asks again.
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsOpen || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
        else if (e.Key is Key.Up or Key.Down && _help is { Signatures.Count: > 1 } help)
        {
            var count = help.Signatures.Count;
            _shownSignature = (_shownSignature + (e.Key == Key.Down ? 1 : count - 1)) % count;
            Render(help);
            e.Handled = true;
        }
    }

    private async Task RequestAsync(char? trigger, bool isRetrigger)
    {
        if (_document() is not { } document || _editor.Document is null)
        {
            Hide();
            return;
        }

        _request?.Cancel();
        var cts = _request = new CancellationTokenSource();
        var offset = _editor.CaretOffset;

        SignatureHelp? help = null;
        foreach (var provider in _service.SignatureHelpProviders.ToList())
        {
            try
            {
                help = await provider.GetSignatureHelpAsync(document, offset, trigger, isRetrigger, cts.Token);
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

            if (help is { Signatures.Count: > 0 })
            {
                break;
            }
        }

        if (cts.IsCancellationRequested || !ReferenceEquals(_document(), document))
        {
            return;
        }

        if (help is not { Signatures.Count: > 0 })
        {
            Hide();
            return;
        }

        // Keep the overload the user picked with Up/Down while the list stays the same.
        _shownSignature = _help is { } previous && previous.Signatures.Count == help.Signatures.Count && IsOpen
            ? _shownSignature
            : help.ActiveSignature;
        _help = help;
        Render(help);
        Place();
    }

    private void Render(SignatureHelp help)
    {
        var signature = help.Signatures[Math.Clamp(_shownSignature, 0, help.Signatures.Count - 1)];
        var activeIndex = signature.ActiveParameter ?? help.ActiveParameter;
        var active = activeIndex >= 0 && activeIndex < signature.Parameters.Count ? signature.Parameters[activeIndex] : null;

        _content.Children.Clear();

        var label = new TextBlock
        {
            FontFamily = MarkdownView.CodeFont,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        };
        var inlines = label.Inlines ??= new InlineCollection();
        if (help.Signatures.Count > 1)
        {
            inlines.Add(new Run($"{_shownSignature + 1}/{help.Signatures.Count}  ") { Foreground = MarkdownView.Brush(_content, "Ide.TextMuted") });
        }

        (int, int)? emphasis = active is { End: > 0 } parameter && parameter.End <= signature.Label.Length
            ? (parameter.Start, parameter.End)
            : null;
        MarkdownView.AddCode(inlines, signature.Label, _document()?.LanguageId, emphasis, _content);

        _content.Children.Add(label);

        if (active?.Documentation is { Length: > 0 } parameterDocs)
        {
            MarkdownView.AddBlocks(_content, HoverMarkdown.Parse(parameterDocs), _content, _document()?.LanguageId);
        }

        if (signature.Documentation is { Length: > 0 } docs)
        {
            var panel = new StackPanel { Spacing = 6, Opacity = 0.8 };
            MarkdownView.AddBlocks(panel, HoverMarkdown.Parse(docs), _content, _document()?.LanguageId);
            _content.Children.Add(panel);
        }
    }

    /// <summary>Above the caret line, where the hint does not cover what is being typed or the completion list below it.</summary>
    private void Place()
    {
        var textView = _editor.TextArea.TextView;
        var caret = _editor.TextArea.Caret;
        if (_popup.IsOpen && caret.Line == _placedLine)
        {
            return; // stays where it opened while the call is typed on this line
        }

        _placedLine = caret.Line;
        var top = textView.GetVisualPosition(caret.Position, VisualYPosition.LineTop) - textView.ScrollOffset;

        CodePopup.OpenAtLine(_popup, textView, top, 40);
    }
}
