using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Atoll.App.Editor;
using Atoll.App.Workspace;
using Atoll.Core.Files;

namespace Atoll.App;

/// <summary>
/// Dragging with the mouse, inside the window (no system drag and drop): a tab along its strip changes the
/// order, onto the other half's strip or code moves it there, onto the right or left part of the only half
/// splits the editor; a file from the tree opens where it is dropped, on a folder of the tree
/// it moves there (with Ctrl: a copy). With Ctrl held a file tab stays where it
/// is and its file opens in the other half too. A semi-transparent copy of the tab follows the mouse ("+" with
/// Ctrl), the place it goes to is lit; Esc cancels.
/// </summary>
public partial class MainWindow
{
    /// <summary>How far the mouse moves with the button down before a click becomes a drag.</summary>
    private const double DragThreshold = 6;

    private enum DropKind { None, Strip, Group, SplitRight, SplitLeft, Folder }

    private readonly record struct DropTarget(DropKind Kind, EditorGroup? Group, int Index, Rect Highlight, string? Folder = null);

    /// <summary>What is pressed and may become a drag: a tab or a file of the tree.</summary>
    private sealed class DragState
    {
        public EditorTab? Tab { get; init; }
        public string? FilePath { get; init; }

        /// <summary>A folder of the tree: it can only go to another folder.</summary>
        public bool IsFolder { get; init; }
        public string Title { get; init; } = "";
        public Point Start { get; init; }
        public bool Started { get; set; }
        public DropTarget Target { get; set; }

        /// <summary>Ctrl is held: the file opens where it is dropped and stays where it was.</summary>
        public bool Copy { get; set; }
    }

    private DragState? _drag;
    private Border? _dragGhost;
    private TextBlock? _dragGhostText;
    private Border? _dropHighlight;

    private void InitTabDrag()
    {
        AddHandler(PointerMovedEvent, OnDragPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnDragPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(drop: false), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && _drag is { Started: true })
            {
                EndDrag(drop: false);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        // A file pressed in the tree may be dragged into a half.
        FileList.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
                && (e.Source as Control)?.DataContext is FileTreeRow row)
            {
                _drag = new DragState { FilePath = row.FullPath, IsFolder = row.IsDirectory, Title = row.Name, Start = e.GetPosition(this) };
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        GroupSplitter.DoubleTapped += (_, _) => EqualizeGroups();
    }

    /// <summary>A left press on a tab: it may become a drag (called from the tab's press handler).</summary>
    private void BeginTabPress(EditorTab tab, PointerPressedEventArgs e) =>
        _drag = new DragState { Tab = tab, Title = tab.Title, Start = e.GetPosition(this) };

    private void OnDragPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_drag is not { } drag)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            EndDrag(drop: false);
            return;
        }

        var position = e.GetPosition(this);
        if (!drag.Started)
        {
            var moved = position - drag.Start;
            if (Math.Abs(moved.X) < DragThreshold && Math.Abs(moved.Y) < DragThreshold)
            {
                return;
            }

            drag.Started = true;
            ShowGhost(drag.Title);
        }

        Canvas.SetLeft(_dragGhost!, position.X + 12);
        Canvas.SetTop(_dragGhost!, position.Y + 8);
        SetDragCopy(drag, e.KeyModifiers.HasFlag(KeyModifiers.Control));
        drag.Target = FindDropTarget(drag, position);
        ShowDropHighlight(drag.Target);
        e.Handled = true;
    }

    private void OnDragPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_drag is { Started: true } drag)
        {
            e.Handled = true;
            SetDragCopy(drag, e.KeyModifiers.HasFlag(KeyModifiers.Control));
            EndDrag(drop: true);
        }
        else
        {
            _drag = null; // a click: the tab was activated on press
        }
    }

    private void EndDrag(bool drop)
    {
        var drag = _drag;
        _drag = null;
        DragLayer.Children.Clear();
        _dragGhost = null;
        _dragGhostText = null;
        _dropHighlight = null;
        if (drop && drag is { Started: true })
        {
            Drop(drag);
        }
    }

    // ---------- Where it goes ----------

    private DropTarget FindDropTarget(DragState drag, Point position)
    {
        if (drag.FilePath is { } moved && BoundsInWindow(FileList) is { } tree && FileList.IsEffectivelyVisible && tree.Contains(position))
        {
            return FindFolderTarget(moved, drag.Copy, position, tree);
        }

        if (drag.IsFolder)
        {
            return default;
        }

        foreach (var group in _groups)
        {
            var ui = group.Ui;
            if (BoundsInWindow(ui) is not { } bounds || !bounds.Contains(position))
            {
                continue;
            }

            // The tab strip (its whole row): a place between the tabs.
            if (BoundsInWindow(ui.TabScroll) is { } strip && position.Y <= strip.Bottom + 4)
            {
                var (index, x) = InsertionPoint(group, position);
                return new DropTarget(DropKind.Strip, group, index, new Rect(x - 1.5, strip.Top + 4, 3, strip.Height - 6));
            }

            // The code area: with one half its left or right part splits it, the middle keeps the tab there.
            var body = new Rect(bounds.X, BoundsInWindow(ui.TabScroll)?.Bottom ?? bounds.Y, bounds.Width,
                bounds.Bottom - (BoundsInWindow(ui.TabScroll)?.Bottom ?? bounds.Y));
            var canSplit = _groups.Count < 2
                && (drag.FilePath is not null || group.Tabs.Count > 1 || drag.Tab?.Group != group || IsCopyDrag(drag));
            if (canSplit && position.X > body.X + body.Width * 2 / 3)
            {
                return new DropTarget(DropKind.SplitRight, group, -1, body.WithX(body.X + body.Width / 2).WithWidth(body.Width / 2).Deflate(6));
            }

            if (canSplit && position.X < body.X + body.Width / 3)
            {
                return new DropTarget(DropKind.SplitLeft, group, -1, body.WithWidth(body.Width / 2).Deflate(6));
            }

            return new DropTarget(DropKind.Group, group, -1, body.Deflate(6));
        }

        return default;
    }

    /// <summary>In the tree: into the folder under the mouse, or the one the file under it is in.</summary>
    private DropTarget FindFolderTarget(string path, bool copy, Point position, Rect tree)
    {
        var row = (FileList.InputHitTest(position - tree.Position) as Control)?.DataContext as FileTreeRow;
        var into = row is { IsDirectory: false } ? _tree.Parent(row) : row;
        var folder = into?.FullPath ?? _tree.RootPath!;
        if (!FileOperations.FitsInto(path, folder) || (!copy && string.Equals(System.IO.Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase)))
        {
            return default;
        }

        var place = into is not null && FileList.ContainerFromItem(into) is Control container && BoundsInWindow(container) is { } box
            ? box.Intersect(tree)
            : tree;
        return new DropTarget(DropKind.Folder, null, -1, place, folder);
    }

    /// <summary>The index a tab dropped at the mouse would get in the strip, and the x of the gap there.</summary>
    private (int Index, double X) InsertionPoint(EditorGroup group, Point position)
    {
        var strip = group.Ui.TabStrip;
        var lastRight = BoundsInWindow(group.Ui.TabScroll)?.X + 6 ?? position.X;
        for (var i = 0; i < group.Tabs.Count; i++)
        {
            if (strip.ContainerFromIndex(i) is not Control container || BoundsInWindow(container) is not { } box)
            {
                continue;
            }

            if (position.X < box.Center.X)
            {
                return (i, box.X);
            }

            lastRight = box.Right;
        }

        return (group.Tabs.Count, lastRight);
    }

    private Rect? BoundsInWindow(Control control) =>
        control.IsVisible && control.TranslatePoint(new Point(0, 0), this) is { } origin
            ? new Rect(origin, control.Bounds.Size)
            : null;

    // ---------- What the user sees ----------

    /// <summary>A file tab dragged with Ctrl: its file opens where it is dropped, the tab stays.</summary>
    private static bool IsCopyDrag(DragState drag) => drag.Copy && drag.Tab is { Kind: TabKind.File };

    private void SetDragCopy(DragState drag, bool copy)
    {
        drag.Copy = copy;
        if (_dragGhostText is { } text)
        {
            text.Text = (IsCopyDrag(drag) || (copy && drag.FilePath is not null) ? "+ " : "") + drag.Title;
        }
    }

    private void ShowGhost(string title)
    {
        var text = new TextBlock { Text = title, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        _dragGhostText = text;
        _dragGhost = new Border { Child = text, Opacity = 0.85 };
        _dragGhost.Classes.Add("tab");
        _dragGhost.Classes.Add("active");
        _dragGhost.Classes.Add("dragGhost");
        _dropHighlight = new Border { IsVisible = false };
        _dropHighlight.Classes.Add("dropTarget");
        DragLayer.Children.Add(_dropHighlight);
        DragLayer.Children.Add(_dragGhost);
    }

    private void ShowDropHighlight(DropTarget target)
    {
        if (_dropHighlight is not { } highlight)
        {
            return;
        }

        highlight.IsVisible = target.Kind != DropKind.None;
        if (!highlight.IsVisible)
        {
            return;
        }

        highlight.Classes.Set("bar", target.Kind == DropKind.Strip);
        Canvas.SetLeft(highlight, target.Highlight.X);
        Canvas.SetTop(highlight, target.Highlight.Y);
        highlight.Width = Math.Max(0, target.Highlight.Width);
        highlight.Height = Math.Max(0, target.Highlight.Height);
    }

    // ---------- Dropping ----------

    private void Drop(DragState drag)
    {
        var target = drag.Target;
        if (target is { Kind: DropKind.Folder, Folder: { } folder })
        {
            _ = DropInTreeAsync(drag.FilePath!, folder, drag.Copy);
            return;
        }

        if (target.Kind == DropKind.None || target.Group is not { } group)
        {
            return;
        }

        if (drag.FilePath is { } path)
        {
            _ = DropFileAsync(path, target, drag.Copy);
            return;
        }

        if (drag.Tab is not { } tab || !_tabs.Contains(tab))
        {
            return;
        }

        if (IsCopyDrag(drag))
        {
            DropCopy(tab, target);
            return;
        }

        switch (target.Kind)
        {
            case DropKind.Strip:
                MoveTabToGroup(tab, group, activate: true, target.Index);
                break;
            case DropKind.Group:
                MoveTabToGroup(tab, group);
                break;
            case DropKind.SplitRight:
                MoveTabToGroup(tab, EnsureSecondGroup());
                break;
            case DropKind.SplitLeft:
                SplitLeftWith(tab);
                break;
        }
    }

    /// <summary>Ctrl+drop of a file tab: the file opens there too; within its own half the tab only moves along.</summary>
    private void DropCopy(EditorTab tab, DropTarget target)
    {
        switch (target.Kind)
        {
            case DropKind.Strip or DropKind.Group when ReferenceEquals(target.Group, tab.Group):
                MoveTabToGroup(tab, target.Group!, activate: true, target.Kind == DropKind.Strip ? target.Index : -1);
                break;
            case DropKind.Strip:
                OpenInGroup(tab, target.Group!, target.Index);
                break;
            case DropKind.Group:
                OpenInGroup(tab, target.Group!);
                break;
            case DropKind.SplitRight:
                OpenInGroup(tab, EnsureSecondGroup());
                break;
            case DropKind.SplitLeft:
                OpenInGroup(tab, NewLeftHalf());
                break;
        }
    }

    /// <summary>
    /// Everything of the only half moves to a new right half (the shown tab stays shown there); the first half,
    /// empty now, is returned for what comes on the left.
    /// </summary>
    private EditorGroup NewLeftHalf()
    {
        var first = _groups[0];
        if (first.Tabs.Count == 0)
        {
            return first;
        }

        var right = EnsureSecondGroup();
        var shown = first.Active;
        foreach (var tab in first.Tabs.ToList())
        {
            // The empty first half stays: the caller puts a tab there right away.
            MoveTabToGroup(tab, right, activate: false, removeEmptySource: false);
        }

        if (shown is not null)
        {
            Activate(shown);
        }

        return first;
    }

    /// <summary>The tab stays (or comes) on the left, everything else of the only half goes to a new right half.</summary>
    private void SplitLeftWith(EditorTab tab)
    {
        var first = _groups[0];
        var others = first.Tabs.Where(t => !ReferenceEquals(t, tab)).ToList();
        var shownOther = ReferenceEquals(first.Active, tab) ? others.FirstOrDefault() : first.Active;
        if (others.Count == 0 && ReferenceEquals(tab.Group, first))
        {
            return; // nothing to put on the right
        }

        var right = EnsureSecondGroup();
        foreach (var other in others)
        {
            MoveTabToGroup(other, right, activate: false);
        }

        if (shownOther is not null && right.Tabs.Contains(shownOther))
        {
            Activate(shownOther);
        }

        MoveTabToGroup(tab, first);
    }

    private async System.Threading.Tasks.Task DropFileAsync(string path, DropTarget target, bool copy)
    {
        var group = target.Kind switch
        {
            DropKind.SplitRight => EnsureSecondGroup(),
            DropKind.SplitLeft => NewLeftHalf(), // what is open now moves to the right, the file opens on the left
            _ => target.Group!,
        };

        bool Same(EditorTab t) => t.Kind == TabKind.File && string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase);

        // A file already open: shown if it is in that half; otherwise it moves there (with Ctrl: opens there too).
        if (group.Tabs.FirstOrDefault(Same) is { } here)
        {
            Activate(here);
        }
        else if (_tabs.FirstOrDefault(Same) is { } open)
        {
            if (copy)
            {
                OpenInGroup(open, group);
            }
            else
            {
                MoveTabToGroup(open, group);
            }
        }
        else
        {
            FocusGroup(group);
            await OpenFileAsync(path, activate: true);
        }

        if (_groups.Contains(group))
        {
            RemoveGroupIfEmpty(group); // the file could not be opened in the new left half
        }
    }

    /// <summary>A double click on the gap between the halves: equal widths.</summary>
    private void EqualizeGroups()
    {
        if (_groups.Count > 1)
        {
            LayoutGroups();
        }
    }
}
