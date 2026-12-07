using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Atoll.App.UI;

/// <summary>One section of the settings tab: its name, icon and content (created when first opened).</summary>
public sealed record SettingsSection(string Id, string Title, string Icon, Func<Control> Create, Action? Shown = null);

/// <summary>
/// The "Settings" tab: sections on the left (Appearance, Plugins, Tools…), the open one on the
/// right. A section's content is built the first time it is opened.
/// </summary>
public sealed class SettingsView : UserControl
{
    private readonly List<(SettingsSection Section, Button Button)> _sections = new();
    private readonly Dictionary<string, Control> _built = new();
    private readonly ContentControl _content = new();

    public SettingsView(IEnumerable<SettingsSection> sections)
    {
        var nav = new StackPanel { Spacing = 2, Margin = new Thickness(12, 18, 8, 12) };
        nav.Children.Add(new TextBlock
        {
            Text = Atoll.Core.Localization.L.T("settings.title", "Settings"),
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(10, 0, 0, 12),
        });

        foreach (var section in sections)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(IconView.Create(section.Icon, 16));
            row.Children.Add(new TextBlock { Text = section.Title, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            button.Classes.Add("settingsNav");
            Avalonia.Automation.AutomationProperties.SetName(button, section.Title);
            button.Click += (_, _) => Show(section.Id);
            _sections.Add((section, button));
            nav.Children.Add(button);
        }

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("190,*") };
        layout.Children.Add(nav);
        Grid.SetColumn(_content, 1);
        layout.Children.Add(_content);
        Content = layout;
    }

    public string? Current { get; private set; }

    public void Show(string id)
    {
        foreach (var (section, button) in _sections)
        {
            var selected = section.Id == id;
            button.Classes.Set("selected", selected);
            if (!selected)
            {
                continue;
            }

            if (!_built.TryGetValue(id, out var control))
            {
                control = section.Create();
                _built[id] = control;
            }

            _content.Content = control;
            Current = id;
            section.Shown?.Invoke();
        }
    }
}

/// <summary>An icon from <see cref="Atoll.Sdk.UI.Icons"/> (a 24×24 path) drawn as a theme-colored line.</summary>
public static class IconView
{
    public static Control Create(string data, double size)
    {
        var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data), Width = 24, Height = 24 };
        path.Classes.Add("icon");
        return new Viewbox { Width = size, Height = size, Child = path, VerticalAlignment = VerticalAlignment.Center };
    }
}
