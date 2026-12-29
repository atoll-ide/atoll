using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Atoll.App.Editor;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>The menu of the code: right click, or the menu key / Shift+F10 at the caret.</summary>
public partial class MainWindow
{
    private void OnEditorContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_active is not { HasEditor: true } tab || Editor.Document is not { } document)
        {
            return;
        }

        var view = Editor.TextArea.TextView;
        var byMouse = e.TryGetPosition(view, out var point);
        if (byMouse && point.X < 0)
        {
            return; // line numbers, breakpoints: they have menus of their own
        }

        e.Handled = true;
        _codeCompletion.Reset();
        HideCodePopups();
        if (byMouse && view.GetPositionFloor(point + view.ScrollOffset) is { } position)
        {
            // On a selection the menu is about it, elsewhere about the place that was clicked.
            var offset = document.GetOffset(position.Location);
            if (Editor.SelectionLength == 0 || offset < Editor.SelectionStart || offset > Editor.SelectionStart + Editor.SelectionLength)
            {
                Editor.SelectionLength = 0;
                Editor.CaretOffset = offset;
            }
        }

        var menu = BuildEditorMenu(tab);
        if (!byMouse)
        {
            var caret = Editor.TextArea.Caret.CalculateCaretRectangle();
            menu.PlacementTarget = view;
            menu.Placement = PlacementMode.AnchorAndGravity;
            menu.PlacementRect = new Rect(caret.Position - view.ScrollOffset, caret.Size);
            menu.PlacementAnchor = PopupAnchor.BottomLeft;
            menu.PlacementGravity = PopupGravity.BottomRight;
        }

        menu.Closed += (_, _) => Editor.TextArea.Focus();
        menu.Open(Editor);
    }

    private ContextMenu BuildEditorMenu(EditorTab tab)
    {
        var menu = new ContextMenu();
        void Item(string header, string? gesture, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, InputGesture = MenuGesture(gesture) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        void Registered(string id)
        {
            if (_commandsById.TryGetValue(id, out var command))
            {
                Item(command.Title, ShortcutOf(id), command.Run);
            }
        }

        var editable = tab.Kind == TabKind.File;
        var selected = Editor.SelectionLength > 0;
        Item(L.T("editorMenu.cut", "Cut"), "Ctrl+X", () => Editor.Cut(), editable && selected);
        Item(L.T("editorMenu.copy", "Copy"), "Ctrl+C", () => Editor.Copy(), selected);
        Item(L.T("editorMenu.paste", "Paste"), "Ctrl+V", () => Editor.Paste(), editable);
        Item(L.T("editorMenu.selectAll", "Select All"), "Ctrl+A", () => Editor.SelectAll());
        if (!editable)
        {
            return menu;
        }

        if (tab.EditorDocument is { } document && _languages.Servers.Any(s => !s.Additional && s.Languages.Contains(document.LanguageId)))
        {
            menu.Items.Add(new Separator());
            Registered("nav.definition");
            Registered("nav.references");
            Registered("nav.implementation");
            menu.Items.Add(new Separator());
            Registered("editor.rename");
            Registered("editor.codeActions");
            Registered("editor.format");
        }

        menu.Items.Add(new Separator());
        Registered("editor.lineComment");
        Registered("palette.commands");
        return menu;
    }

    // ---------- For tests/Atoll.App.Tests ----------

    internal int EditorMenuForTests => BuildEditorMenu(_active!).Items.Count;
}
