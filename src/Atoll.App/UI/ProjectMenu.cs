using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Atoll.App.Theme;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>
/// The menu of the project button: recent folders, one line each — a colored tile with the first letters, the
/// name, where it is — then "open". The ✕ under the cursor (or Delete) takes a folder off the list.
/// </summary>
public static class ProjectMenu
{
    private const double RowWidth = 380;

    /// <summary>Over the columns a menu keeps free on the right for keys and submenus: there are none here.</summary>
    private static readonly Thickness RowMargin = new(0, 0, -24, 0);

    public static MenuFlyout Create(IReadOnlyList<string> recent, bool dark, Action<string> open, Action<string> openNew, Action<string> forget,
        Action openFolder, Action openFile, Action newWindow)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        if (recent.Count > 0)
        {
            var caption = new TextBlock { Text = L.T("project.recent", "Recent"), FontWeight = FontWeight.SemiBold };
            caption.Classes.Add("caption");
            var head = new MenuItem { Header = caption, IsEnabled = false };
            var separator = new Separator();
            menu.Items.Add(head);
            foreach (var path in recent)
            {
                menu.Items.Add(Row(path, dark, open, openNew, item =>
                {
                    forget(path);
                    var next = menu.Items.IndexOf(item);
                    menu.Items.Remove(item);
                    if (ReferenceEquals(menu.Items[1], separator))
                    {
                        menu.Items.Remove(head);
                        menu.Items.Remove(separator);
                        next = 0;
                    }

                    // The keyboard goes on from the same place.
                    menu.Items.Skip(next).Concat(menu.Items.Take(next).Reverse()).OfType<MenuItem>().FirstOrDefault(i => i.IsEnabled)?.Focus();
                }));
            }

            menu.Items.Add(separator);
        }

        menu.Items.Add(Command(Icons.Folder, L.T("project.openFolder", "Open Folder…"), new KeyGesture(Key.O, KeyModifiers.Control), openFolder));
        menu.Items.Add(Command(Icons.File, L.T("project.openFile", "Open File…"), new KeyGesture(Key.O, KeyModifiers.Control | KeyModifiers.Shift), openFile));
        menu.Items.Add(Command(Icons.NewWindow, L.T("project.newWindow", "New Window"), new KeyGesture(Key.N, KeyModifiers.Control | KeyModifiers.Shift), newWindow));
        return menu;
    }

    public static string FolderName(string path)
    {
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private static MenuItem Command(string icon, string title, KeyGesture gesture, Action run)
    {
        // The keys are a part of the row: a menu gives them a column of its own, empty next to the folders.
        var keys = new TextBlock { Text = gesture.ToString(), VerticalAlignment = VerticalAlignment.Center };
        keys.Classes.Add("caption");
        var line = new DockPanel { Width = RowWidth, Margin = RowMargin, HorizontalSpacing = 10 };
        DockPanel.SetDock(keys, Dock.Right);
        line.Children.Add(new Border { Width = 22, Child = Icons.View(icon, 16) });
        line.Children.Add(keys);
        line.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        var item = new MenuItem { Header = line };
        Avalonia.Automation.AutomationProperties.SetName(item, title);
        Avalonia.Automation.AutomationProperties.SetAcceleratorKey(item, gesture.ToString());
        item.Click += (_, _) => run();
        return item;
    }

    private static MenuItem Row(string path, bool dark, Action<string> open, Action<string> openNew, Action<MenuItem> forget)
    {
        var name = FolderName(path);
        // Without the name: it is already there.
        var where = new TextBlock
        {
            Text = Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? "",
            TextTrimming = TextTrimming.PrefixCharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        where.Classes.Add("caption");

        var another = RowButton(Icons.NewWindow, 14, L.T("project.openNew", "Open in a new window (Ctrl+click)"));
        var remove = RowButton(Icons.Close, 12, L.T("project.forget", "Remove from the list (Delete). The folder itself stays"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { another, remove }, Opacity = 0 }; // keeps its place, so nothing moves under the cursor

        var title = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = RowWidth * 0.6 };
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), Width = RowWidth, Margin = RowMargin, ColumnSpacing = 10 };
        var tile = Tile(name, dark);
        Control[] cells = [tile, title, where, buttons];
        for (var i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn(cells[i], i);
            line.Children.Add(cells[i]);
        }

        var item = new MenuItem { Header = line, Padding = new Thickness(10, 3, 12, 3) };
        Avalonia.Automation.AutomationProperties.SetName(item, $"{name}, {path}");
        // A click says nothing about Ctrl: the press or key before it does.
        var control = false;
        item.AddHandler(InputElement.PointerReleasedEvent, (_, e) => control = e.KeyModifiers.HasFlag(KeyModifiers.Control), RoutingStrategies.Tunnel);
        item.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            if (control && e.Key == Key.Enter)
            {
                e.Handled = true; // the menu itself takes only Enter alone
                item.FindLogicalAncestorOfType<MenuFlyoutPresenter>()?.Close();
                openNew(path);
            }
        }, RoutingStrategies.Tunnel);
        item.Click += (_, _) => (control ? openNew : open)(path);
        item.PointerEntered += (_, _) => buttons.Opacity = 1;
        item.PointerExited += (_, _) => buttons.Opacity = 0;
        another.Click += (_, e) =>
        {
            e.Handled = true;
            item.FindLogicalAncestorOfType<MenuFlyoutPresenter>()?.Close();
            openNew(path);
        };
        remove.Click += (_, e) =>
        {
            e.Handled = true;
            forget(item);
        };
        item.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete)
            {
                e.Handled = true;
                forget(item);
            }
        };
        return item;
    }

    private static Button RowButton(string icon, double size, string tip)
    {
        var button = new Button
        {
            Content = Icons.View(icon, size),
            Width = 22,
            Height = 22,
            Padding = default,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Focusable = false,
        };
        button.Classes.Add("flat");
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetName(button, tip);
        return button;
    }

    /// <summary>The first letters on the project's own color: the same project looks the same every time.</summary>
    private static Control Tile(string name, bool dark)
    {
        var hue = Hue(name);
        return new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(dark ? Oklch.ToColor(0.38, 0.07, hue) : Oklch.ToColor(0.90, 0.05, hue)),
            Child = new TextBlock
            {
                Text = Initials(name),
                FontSize = 10,
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(dark ? Oklch.ToColor(0.92, 0.05, hue) : Oklch.ToColor(0.38, 0.10, hue)),
            },
        };
    }

    private static double Hue(string name)
    {
        uint hash = 2166136261; // not GetHashCode: that one differs from start to start
        foreach (var c in name.ToLowerInvariant())
        {
            hash = (hash ^ c) * 16777619;
        }

        return hash % 24 * 15;
    }

    /// <summary>"Full Stack Open" — FS, "cosmetic-blanc" — CB, "stuudteam" — S.</summary>
    private static string Initials(string name)
    {
        var words = name.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).Take(2);
        var letters = string.Concat(words.Select(w => char.ToUpperInvariant(w[0])));
        return letters.Length > 0 ? letters : "#";
    }
}
