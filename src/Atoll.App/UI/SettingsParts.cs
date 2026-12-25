using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>
/// What every page of the settings is made of, so that they all look the same: the head (title, a line about the
/// page, buttons on the right) stays while the page scrolls; groups of settings; a setting is a row with its name on
/// the left and its control on the right. On/off is a switch, two to four choices are segments, more are a menu.
/// </summary>
public static class SettingsParts
{
    /// <summary>The margin of a page at the left and the right.</summary>
    public const double Side = 28;

    /// <summary>A form is not wider than this: the control must stay near the name of its setting.</summary>
    public const double FormWidth = 760;

    /// <summary>The width of a menu of choices and of a slider with its value.</summary>
    private const double ControlWidth = 250;

    // ---------- The page ----------

    /// <param name="side">Buttons for the whole page, or null.</param>
    public static StackPanel Head(string title, string intro, Control? side = null)
    {
        var head = new StackPanel { Spacing = 4, Margin = new Thickness(Side, 18, Side, 16) };
        var name = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }.WithFontSize(UiFont.Title);
        // The title stands at the same height with buttons and without.
        var line = new Panel { MinHeight = 32, Children = { name } };
        head.Children.Add(side is null ? line : new SideBySide(line, side, minMain: 120));
        head.Children.Add(Details.Caption(intro));
        return head;
    }

    /// <summary>The head above, the content scrolls under it; both are as wide as a form at most.</summary>
    public static Control Page(Control head, Control content)
    {
        content.Margin = new Thickness(Side, 0, Side, 28);
        var page = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        page.Children.Add(new FormFit { Child = head });
        var scroll = new ScrollViewer { Content = new FormFit { Child = content } };
        Grid.SetRow(scroll, 1);
        page.Children.Add(scroll);
        return page;
    }

    /// <summary>Takes the room there is up to the width of a form, at the left (a left-aligned panel would shrink to its content).</summary>
    private sealed class FormFit : Decorator
    {
        private const double Most = FormWidth + 2 * Side;

        protected override Size MeasureOverride(Size availableSize) =>
            base.MeasureOverride(availableSize.WithWidth(Math.Min(Most, availableSize.Width)));

        protected override Size ArrangeOverride(Size finalSize)
        {
            Child?.Arrange(new Rect(0, 0, Math.Min(Most, finalSize.Width), finalSize.Height));
            return finalSize;
        }
    }

    // ---------- Groups and rows ----------

    /// <param name="first">The first one of a page: no gap above it.</param>
    public static TextBlock Group(string title, bool first = false) =>
        new() { Text = title, Classes = { "header" }, Margin = new Thickness(0, first ? 0 : 24, 0, 4) };

    /// <summary>A setting: its name (and what to know about it) on the left, the control on the right.</summary>
    public static Control Row(string title, string? hint, Control control)
    {
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (hint is not null)
        {
            text.Children.Add(Details.Caption(hint));
        }

        return Row(text, control, title);
    }

    public static Control Row(Control text, Control control, string name)
    {
        text.VerticalAlignment = VerticalAlignment.Center;
        control.VerticalAlignment = VerticalAlignment.Center;
        if (AutomationProperties.GetName(control) is null or "")
        {
            AutomationProperties.SetName(control, name);
        }

        return new SideBySide(text, control, minMain: 200) { MinHeight = 32, Margin = new Thickness(0, 5, 0, 5) };
    }

    // ---------- Controls ----------

    public static ToggleSwitch Toggle(bool value, Action<bool> set)
    {
        var toggle = IdeSwitch.Create(value, "");
        toggle.IsCheckedChanged += (_, _) => set(toggle.IsChecked == true);
        return toggle;
    }

    public static Control Segments(IEnumerable<(string Title, bool Selected, Action Click)> items)
    {
        var panel = new WrapPanel { ItemSpacing = 4, LineSpacing = 4 };
        foreach (var (title, selected, click) in items)
        {
            var button = new Button { Content = title, Classes = { "segment" } };
            button.Classes.Set("selected", selected);
            button.Click += (_, _) =>
            {
                foreach (var other in panel.Children)
                {
                    other.Classes.Set("selected", ReferenceEquals(other, button));
                }

                click();
            };
            panel.Children.Add(button);
        }

        return panel;
    }

    /// <summary>A button with the current choice; the others are in its menu.</summary>
    /// <param name="items">Asked for each time the menu opens.</param>
    public static Button Choice(string current, Func<IEnumerable<(string Title, FontFamily? Font, Action Choose)>> items)
    {
        var text = new TextBlock { Text = current, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        content.Children.Add(text);
        var chevron = Icons.View(Icons.ChevronDown, 10);
        Grid.SetColumn(chevron, 1);
        content.Children.Add(chevron);
        var button = new Button { Content = content, Classes = { "segment" }, Width = ControlWidth, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        button.Click += (_, _) =>
        {
            var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
            foreach (var (title, font, choose) in items())
            {
                var item = new MenuItem { Header = title, ToggleType = MenuItemToggleType.Radio, IsChecked = title == text.Text, MinWidth = ControlWidth };
                if (font is not null)
                {
                    item.FontFamily = font;
                }

                item.Click += (_, _) =>
                {
                    text.Text = title;
                    choose();
                };
                menu.Items.Add(item);
            }

            menu.ShowAt(button);
        };
        return button;
    }

    /// <summary>A slider and its value after it.</summary>
    public static Control Slider(IdeSlider slider, TextBlock value)
    {
        value.VerticalAlignment = VerticalAlignment.Center;
        value.TextAlignment = TextAlignment.Right;
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,44"), Width = ControlWidth, HorizontalAlignment = HorizontalAlignment.Left };
        line.Children.Add(slider);
        Grid.SetColumn(value, 1);
        line.Children.Add(value);
        return line;
    }

    public static Button Button(string text, Action click, bool primary = false)
    {
        var button = new Button { Content = text, Classes = { "small" } };
        button.Classes.Set("primary", primary);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>The line above a group of a list; a click folds the group.</summary>
    public static Button FoldingHeader(string title, int count, bool open)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(Icons.Folding(open));
        content.Children.Add(new TextBlock { Text = $"{title} · {count}", Classes = { "header" }, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button
        {
            Content = content,
            Classes = { "flat", "small" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(button, $"{title}, {count}");
        return button;
    }
}
