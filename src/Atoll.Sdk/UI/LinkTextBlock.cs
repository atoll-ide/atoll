using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Atoll.Core.Editing;

namespace Atoll.Sdk.UI;

/// <summary>
/// Wrapped text whose links (bare http/https addresses and Markdown <c>[text](url)</c>) are drawn in the
/// accent color, underlined, and open in the browser on click. Links are runs of the same text, so a long
/// address wraps like the rest of the message.
/// </summary>
public sealed class LinkTextBlock : TextBlock
{
    private readonly List<(int Start, int End, string Url)> _links = new();
    private readonly List<Run> _linkRuns = new();

    public LinkTextBlock(string text)
    {
        TextWrapping = TextWrapping.Wrap;
        var position = 0;
        foreach (var piece in TextLinks.Split(text))
        {
            var run = new Run(piece.Text);
            if (piece.Url is { } url)
            {
                run.TextDecorations = Avalonia.Media.TextDecorations.Underline;
                _linkRuns.Add(run);
                _links.Add((position, position + piece.Text.Length, url));
            }

            Inlines!.Add(run);
            position += piece.Text.Length;
        }
    }

    // The theme's accent is found only once the block is in a window (not yet in the constructor).
    protected override void OnAttachedToLogicalTree(Avalonia.LogicalTree.LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);
        if (this.TryFindResource("Ide.Accent", out var resource) && resource is IBrush accent)
        {
            foreach (var run in _linkRuns)
            {
                run.Foreground = accent;
            }
        }
    }

    private string? LinkAt(PointerEventArgs e)
    {
        if (_links.Count == 0)
        {
            return null;
        }

        var point = e.GetPosition(this);
        var hit = TextLayout.HitTestPoint(point);
        if (!hit.IsInside)
        {
            return null;
        }

        foreach (var (start, end, url) in _links)
        {
            if (hit.TextPosition >= start && hit.TextPosition < end)
            {
                return url;
            }
        }

        return null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Cursor = LinkAt(e) is not null ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || LinkAt(e) is not { } url
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return;
        }

        e.Handled = true; // not a window drag
        if (TopLevel.GetTopLevel(this) is { } top)
        {
            _ = top.Launcher.LaunchUriAsync(uri);
        }
    }
}
