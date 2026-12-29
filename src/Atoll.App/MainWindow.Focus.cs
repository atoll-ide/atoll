using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Atoll.Core.Commands;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// The window without a mouse: F6 and Shift+F6 walk through its parts (each remembers where the focus was),
/// Esc in the top bar or a side island goes back to the code.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<WindowPart, WeakReference<InputElement>> _lastFocus = new();

    private void InitFocus()
    {
        Command("view.files", L.T("command.view.files", "Show the Project Files"), "Ctrl+Shift+E", () =>
        {
            ShowSidePanel(SidePanel.Files);
            Dispatcher.UIThread.Post(() => FocusTree(0), DispatcherPriority.Loaded);
        });
        Command("view.nextPart", L.T("command.view.nextPart", "Go to the Next Part of the Window"), "F6", () => MoveToPart(backward: false));
        Command("view.previousPart", L.T("command.view.previousPart", "Go to the Previous Part of the Window"), "Shift+F6", () => MoveToPart(backward: true));

        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is InputElement element && PartOf(element) is { } part)
            {
                _lastFocus[part] = new WeakReference<InputElement>(element);
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        // On the way down: a ListBox takes Enter for itself (to select the row) before a usual handler sees it.
        FileList.AddHandler(KeyDownEvent, OnFileListKeyDown, RoutingStrategies.Tunnel);
        SearchResults.AddHandler(KeyDownEvent, OnSearchResultsKeyDown, RoutingStrategies.Tunnel);

        foreach (var root in new Control[] { TopBar, LeftBar, LeftIsland, RightIsland, RightBar })
        {
            root.KeyDown += (_, e) =>
            {
                // Bubbling: a filter or a list that uses Esc itself has handled it by now.
                if (e is { Handled: false, Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _active is { HasEditor: true })
                {
                    e.Handled = true;
                    Editor.Focus();
                }
            };
        }
    }

    private Control[] RootsOf(WindowPart part) => part switch
    {
        WindowPart.TopBar => new Control[] { TopBar },
        WindowPart.Left => new Control[] { LeftIsland, LeftBar },
        WindowPart.Editor => new Control[] { GroupsGrid },
        WindowPart.Terminal => new Control[] { TerminalIsland },
        _ => new Control[] { RightIsland, RightBar },
    };

    private WindowPart? PartOf(Visual element)
    {
        foreach (var part in Enum.GetValues<WindowPart>())
        {
            if (RootsOf(part).Any(root => root == element || root.IsVisualAncestorOf(element)))
            {
                return part;
            }
        }

        return null;
    }

    private void MoveToPart(bool backward)
    {
        if (PaletteLayer.IsVisible)
        {
            return; // it is over the whole window, Esc closes it
        }

        var shown = Enum.GetValues<WindowPart>().Where(p => RootsOf(p).Any(r => r.IsEffectivelyVisible)).ToList();
        var from = FocusManager?.GetFocusedElement() is Visual focused ? PartOf(focused) : null;
        // A part may have nothing to focus (an editor area without tabs): go on to the one after it.
        while (WindowParts.Next(shown, from, backward) is { } next)
        {
            if (FocusPart(next))
            {
                return;
            }

            shown.Remove(next);
            from = next;
        }
    }

    /// <summary>
    /// The keyboard into the code. The first file has just made the editor visible: its inner part, which takes the
    /// keys, is not built until the layout, and the focus would stay on the shell around it.
    /// </summary>
    private void FocusCode()
    {
        Editor.Focus();
        if (!Editor.TextArea.IsKeyboardFocusWithin)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_active is { HasEditor: true } && FocusManager?.GetFocusedElement() is var focused && (focused is null || focused == Editor))
                {
                    Editor.TextArea.Focus();
                }
            }, DispatcherPriority.Loaded);
        }
    }

    private bool FocusPart(WindowPart part)
    {
        if (part == WindowPart.Editor && _active is { HasEditor: true } && Editor.IsEffectivelyVisible)
        {
            return Editor.TextArea.Focus(NavigationMethod.Tab);
        }

        if (part == WindowPart.Terminal && _activeTerminal is { } terminal)
        {
            return terminal.View.Focus(NavigationMethod.Tab);
        }

        if (_lastFocus.TryGetValue(part, out var weak) && weak.TryGetTarget(out var last)
            && last is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && PartOf(last) == part
            && last.Focus(NavigationMethod.Tab))
        {
            return true;
        }

        if (part == WindowPart.Left && FileList is { IsEffectivelyVisible: true, ItemCount: > 0 })
        {
            // The files, not the "+" above them.
            return (FileList.ContainerFromIndex(Math.Max(0, FileList.SelectedIndex)) ?? FileList).Focus(NavigationMethod.Tab);
        }

        if (part == WindowPart.Left && FocusTree(0))
        {
            return true; // the files, not the "+" above them
        }

        return RootsOf(part).Where(r => r.IsEffectivelyVisible)
            .Any(root => FirstFocusable(root)?.Focus(NavigationMethod.Tab) == true);
    }

    /// <summary>The first control Tab would stop at; in a list — its selected row.</summary>
    private static InputElement? FirstFocusable(Control root)
    {
        foreach (var element in root.GetVisualDescendants().OfType<InputElement>())
        {
            if (element is GridSplitter || !element.IsEffectivelyVisible || !element.IsEffectivelyEnabled)
            {
                continue;
            }

            if (element is ListBox { ItemCount: > 0 } list)
            {
                return list.ContainerFromIndex(Math.Max(0, list.SelectedIndex)) ?? list.GetRealizedContainers().FirstOrDefault() ?? list;
            }

            if (element.Focusable && KeyboardNavigation.GetIsTabStop(element))
            {
                return element;
            }
        }

        return null;
    }

    // ---------- For tests/Atoll.App.Tests ----------

    internal async System.Threading.Tasks.Task OpenForTestsAsync(string folder, string file)
    {
        OpenFolder(folder);
        await OpenFileAsync(file, activate: true);
    }

    internal bool RunCommandForTests(string id)
    {
        if (!_commandsById.TryGetValue(id, out var command))
        {
            return false;
        }

        command.Run();
        return true;
    }

    internal IEnumerable<(string Id, string Title, IReadOnlyList<string> Defaults)> CommandsForTests => _commands.Select(c => (c.Id, c.Title, (IReadOnlyList<string>)c.Defaults));

    internal void ShowFileForTests() => Activate(_tabs.First(t => t.HasEditor));

    internal bool FocusPartForTests(WindowPart part) => FocusPart(part);

    internal bool IsTypingInCodeForTests => Editor.TextArea.IsKeyboardFocusWithin;

    internal WindowPart? FocusedPartForTests => FocusManager?.GetFocusedElement() is Visual focused ? PartOf(focused) : null;
}
