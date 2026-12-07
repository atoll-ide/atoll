using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using MarkdownPreview.Core;

namespace MarkdownPreview.Views;

/// <summary>
/// The preview of one Markdown file: its top-level blocks in a virtualized list (only the blocks on
/// screen have controls), updated in place so unchanged blocks keep their controls while typing.
/// </summary>
internal sealed class PreviewView : Border
{
    /// <summary>Above this many changed blocks the list is replaced at once instead of block by block.</summary>
    private const int MaxIncrementalChanges = 200;

    private const double WheelStep = 50;

    private readonly ScrollViewer _scroll;
    private readonly ItemsControl _items;
    private ObservableCollection<PreviewBlock> _blocks = new();
    private BlockRenderer _renderer;
    private (int Index, double Fraction)? _pendingScroll;

    public PreviewView(BlockRenderer renderer)
    {
        _renderer = renderer;
        _items = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<PreviewBlock>((block, _) => block is null ? new Panel() : _renderer.Build(block)),
            ItemsSource = _blocks,
            MaxWidth = BlockRenderer.ContentWidth,
            Margin = new Thickness(28, 20, 28, 48),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _items,
        };

        // Code blocks and tables scroll sideways; the wheel over them should still scroll the page.
        _scroll.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);

        Child = _scroll;
        ApplyTheme();
    }

    public IReadOnlyList<PreviewBlock> Blocks => _blocks;

    /// <summary>The theme changed: new colors for every block.</summary>
    public void SetRenderer(BlockRenderer renderer)
    {
        _renderer = renderer;
        ApplyTheme();
        var offset = _scroll.Offset;
        _blocks = new ObservableCollection<PreviewBlock>(_blocks);
        _items.ItemsSource = _blocks;
        Dispatcher.UIThread.Post(() => _scroll.Offset = offset, DispatcherPriority.Background);
    }

    private void ApplyTheme()
    {
        TextElement.SetForeground(this, _renderer.Text);
    }

    /// <summary>Shows newly parsed blocks; blocks equal to the shown ones (same source) are kept with their controls.</summary>
    public void SetBlocks(List<PreviewBlock> next)
    {
        var current = _blocks;
        if (current.Count == 0 || next.Count == 0)
        {
            Replace(next);
            return;
        }

        var (prefix, suffix) = BlockMerge.Common(current, next);
        for (var i = 0; i < prefix; i++)
        {
            current[i].Shift = next[i].Line - current[i].Line;
        }

        for (var i = 1; i <= suffix; i++)
        {
            var kept = current[^i];
            kept.Shift = next[^i].Line - kept.Line;
        }

        var removed = current.Count - prefix - suffix;
        var added = next.Count - prefix - suffix;
        if (removed + added > MaxIncrementalChanges)
        {
            Replace(current.Take(prefix).Concat(next.Skip(prefix).Take(added)).Concat(current.Skip(current.Count - suffix)).ToList());
            return;
        }

        for (var i = 0; i < removed; i++)
        {
            current.RemoveAt(prefix);
        }

        for (var i = 0; i < added; i++)
        {
            current.Insert(prefix + i, next[prefix + i]);
        }
    }

    private void Replace(List<PreviewBlock> blocks)
    {
        _blocks = new ObservableCollection<PreviewBlock>(blocks);
        _items.ItemsSource = _blocks;
    }

    // ---------- Scrolling ----------

    /// <summary>Scrolls so the block at the (fractional, zero-based) source line is at the top, like the editor.</summary>
    public void ScrollToLine(double line)
    {
        if (_blocks.Count == 0)
        {
            return;
        }

        if (line <= 0.01)
        {
            _pendingScroll = null;
            _scroll.Offset = new Vector(_scroll.Offset.X, 0);
            return;
        }

        ScrollToBlock(LineMap.Locate(_blocks, line));
    }

    /// <summary>A "#anchor" link: scrolls to the heading with that id. Returns false if there is none.</summary>
    public bool ScrollToHeading(string id)
    {
        for (var i = 0; i < _blocks.Count; i++)
        {
            if (_blocks[i] is HeadingBlock heading && string.Equals(heading.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                ScrollToBlock((i, 0));
                return true;
            }
        }

        return false;
    }

    private void ScrollToBlock((int Index, double Fraction) target)
    {
        if (_items.ContainerFromIndex(target.Index) is null)
        {
            // Not realized yet: bring it in, then align it after the layout pass.
            _items.ScrollIntoView(target.Index);
            _pendingScroll = target;
            Dispatcher.UIThread.Post(ApplyPendingScroll, DispatcherPriority.Background);
            return;
        }

        _pendingScroll = target;
        ApplyPendingScroll();
    }

    private void ApplyPendingScroll()
    {
        if (_pendingScroll is not { } target)
        {
            return;
        }

        _pendingScroll = null;
        if (_items.ContainerFromIndex(target.Index) is not { } container || container.TranslatePoint(default, _items) is not { } top)
        {
            return;
        }

        var y = _items.Margin.Top + top.Y + target.Fraction * container.Bounds.Height - 8;
        _scroll.Offset = new Vector(_scroll.Offset.X, Math.Max(0, y));
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.Y == 0)
        {
            return; // Shift+wheel scrolls a wide table or code block sideways
        }

        _pendingScroll = null;
        var max = Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height);
        _scroll.Offset = new Vector(_scroll.Offset.X, Math.Clamp(_scroll.Offset.Y - e.Delta.Y * WheelStep, 0, max));
        e.Handled = true;
    }
}
