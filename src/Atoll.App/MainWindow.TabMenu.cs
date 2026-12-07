using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Atoll.App.Editor;
using Atoll.Core.Editing;

namespace Atoll.App;

/// <summary>Editor tabs: the right-click menu (close others, copy path, show in the tree) and Ctrl+Shift+T.</summary>
public partial class MainWindow
{
    private readonly ClosedTabs _closedTabs = new();

    private void InitTabMenu()
    {
        Command("tabs.reopen", "Открыть закрытую вкладку", "Ctrl+Shift+T", () => _ = ReopenClosedTabAsync());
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
            StatusText.Text = "Закрытых вкладок нет";
            return;
        }

        await OpenFileAsync(closed.Path, activate: true);
        if (_active is { FilePath: { } path, Document: { } document } && string.Equals(path, closed.Path, StringComparison.OrdinalIgnoreCase))
        {
            Editor.CaretOffset = Math.Clamp(closed.CaretOffset, 0, document.TextLength);
            BringCaretToView();
        }
    }

    private void ShowTabMenu(EditorTab tab, Control anchor)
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

        Item("Закрыть", "Ctrl+W", () => _ = CloseTabAsync(tab));
        Item("Закрыть остальные", null, () => _ = CloseTabsAsync(strip.Where(t => !ReferenceEquals(t, tab)).ToList()), strip.Count > 1);
        Item("Закрыть справа", null, () => _ = CloseTabsAsync(strip.Skip(index + 1).ToList()), index < strip.Count - 1);
        Item("Закрыть все", null, () => _ = CloseAllTabsAsync());

        menu.Items.Add(new Separator());
        var otherSide = _groups.Count < 2 ? "справа" : "в другой половине";
        if (tab.Kind == TabKind.File)
        {
            Item($"Открыть и {otherSide}", null, () => OpenInOtherGroup(tab), tab.Twin is null);
        }

        Item("Перенести в другую половину", null, () => MoveToOtherGroup(tab), _groups.Count > 1 || strip.Count > 1);

        if (tab.FilePath is { } path)
        {
            menu.Items.Add(new Separator());
            Item("Копировать путь", null, () => _ = CopyTextAsync(path));
            if (_tree.RootPath is { } root && !Path.GetRelativePath(root, path).StartsWith("..", StringComparison.Ordinal))
            {
                Item("Копировать путь от проекта", null, () => _ = CopyTextAsync(Path.GetRelativePath(root, path).Replace('\\', '/')));
                Item("Показать в дереве", null, () => RevealInTree(path));
            }
        }

        menu.Items.Add(new Separator());
        Item("Открыть закрытую вкладку", "Ctrl+Shift+T", () => _ = ReopenClosedTabAsync(), _closedTabs.Count > 0);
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
            StatusText.Text = $"Скопировано: {text}";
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
