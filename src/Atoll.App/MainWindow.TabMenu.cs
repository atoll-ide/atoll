using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Atoll.App.Editor;
using Atoll.Core.Editing;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>Editor tabs: the right-click menu (close others, copy path, show in the tree) and Ctrl+Shift+T.</summary>
public partial class MainWindow
{
    private readonly ClosedTabs _closedTabs = new();

    private void InitTabMenu()
    {
        Command("tabs.reopen", L.T("command.tabs.reopen", "Reopen Closed Tab"), "Ctrl+Shift+T", () => _ = ReopenClosedTabAsync());
        Command("tabs.menu", L.T("command.tabs.menu", "Menu of the Tab"), null, () =>
        {
            if (_active is { } tab && TabStrip.ContainerFromItem(tab) is { } container)
            {
                ShowTabMenu(tab, container, atPointer: false);
            }
        });
    }

    /// <summary>Called by CloseTabAsync just before a file tab goes away.</summary>
    private void RememberClosedTab(EditorTab tab)
    {
        if (tab is { Kind: TabKind.File, FilePath: { } path })
        {
            StorePosition(tab);
            _closedTabs.Push(path, tab.CaretOffset);
        }
    }

    private async Task ReopenClosedTabAsync()
    {
        if (_closedTabs.Pop(File.Exists) is not { } closed)
        {
            StatusText.Text = L.T("tabs.noClosed", "No closed tabs");
            return;
        }

        await OpenFileAsync(closed.Path, activate: true);
        if (_active is { FilePath: { } path, Document: { } document } && string.Equals(path, closed.Path, StringComparison.OrdinalIgnoreCase))
        {
            Editor.CaretOffset = Math.Clamp(closed.CaretOffset, 0, document.TextLength);
            BringCaretToView();
        }
    }

    private void ShowTabMenu(EditorTab tab, Control anchor, bool atPointer = true)
    {
        var strip = tab.Group?.Tabs ?? _group.Tabs;
        var index = strip.IndexOf(tab);
        var menu = new ContextMenu();

        void Item(string header, string? gesture, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            if (gesture is not null)
            {
                item.InputGesture = KeyGesture.Parse(gesture);
            }

            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        Item(L.T("tabs.close", "Close"), "Ctrl+W", () => _ = CloseTabAsync(tab));
        Item(L.T("tabs.closeOthers", "Close Others"), null, () => _ = CloseTabsAsync(strip.Where(t => !ReferenceEquals(t, tab)).ToList()), strip.Count > 1);
        Item(L.T("tabs.closeRight", "Close to the Right"), null, () => _ = CloseTabsAsync(strip.Skip(index + 1).ToList()), index < strip.Count - 1);
        Item(L.T("tabs.closeAll", "Close All"), null, () => _ = CloseAllTabsAsync());

        menu.Items.Add(new Separator());
        var openTwin = _groups.Count < 2
            ? L.T("tabs.openRightToo", "Open on the Right Too")
            : L.T("tabs.openInOtherHalfToo", "Open in the Other Half Too");
        if (tab.Kind == TabKind.File)
        {
            Item(openTwin, null, () => OpenInOtherGroup(tab), tab.Twin is null);
        }

        Item(L.T("tabs.moveToOtherHalf", "Move to the Other Half"), null, () => MoveToOtherGroup(tab), _groups.Count > 1 || strip.Count > 1);

        if (tab.FilePath is { } path)
        {
            menu.Items.Add(new Separator());
            Item(L.T("tree.rename", "Rename…"), null, () => _ = RenameAsync(path));
            Item(L.T("command.file.history", "File History"), null, () => ShowHistory(path));
            Item(L.T("tabs.copyPath", "Copy Path"), null, () => _ = CopyTextAsync(path));
            if (_tree.RootPath is { } root && !Path.GetRelativePath(root, path).StartsWith("..", StringComparison.Ordinal))
            {
                Item(L.T("tabs.copyRelativePath", "Copy Relative Path"), null, () => _ = CopyTextAsync(Path.GetRelativePath(root, path).Replace('\\', '/')));
                Item(L.T("tabs.revealInTree", "Reveal in File Tree"), null, () => RevealInTree(path));
            }
        }

        menu.Items.Add(new Separator());
        Item(L.T("command.tabs.reopen", "Reopen Closed Tab"), "Ctrl+Shift+T", () => _ = ReopenClosedTabAsync(), _closedTabs.Count > 0);
        if (!atPointer)
        {
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        }

        menu.Open(anchor);
    }

    /// <summary>Closes the tabs one by one; stops when the user cancels the save question.</summary>
    private async Task CloseTabsAsync(System.Collections.Generic.IEnumerable<EditorTab> tabs)
    {
        foreach (var tab in tabs.ToList())
        {
            await CloseTabAsync(tab);
            if (_tabs.Contains(tab))
            {
                return;
            }
        }
    }

    private async Task CopyTextAsync(string text)
    {
        if (Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
            StatusText.Text = L.T("status.copied", "Copied: {0}", text);
        }
    }

    private void RevealInTree(string path)
    {
        ShowSidePanel(SidePanel.Files);
        if (_tree.Reveal(path) is { } row)
        {
            FileList.SelectedItem = row;
            FileList.ScrollIntoView(row);
        }
    }
}
