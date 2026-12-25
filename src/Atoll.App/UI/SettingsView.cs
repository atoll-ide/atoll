using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>One section of the settings tab: its name, icon and content (created when first opened).</summary>
public sealed record SettingsSection(string Id, string Title, string Icon, Func<Control> Create, Action? Shown = null);

/// <summary>
/// The "Settings" tab: sections on the left (Appearance, Plugins, Tools…), the open one on the
/// right. A section's content is built the first time it is opened.
/// </summary>
public sealed class SettingsView : UserControl
{
    /// <summary>Narrower than this, the sections are a column of icons: the page needs the room.</summary>
    private const double CompactBelow = 620;

    private readonly List<Control> _navTexts = new();
    private readonly StackPanel _nav;
    private readonly Grid _layout;
    private bool _compact;

    private readonly List<(SettingsSection Section, Button Button)> _sections = new();
    private readonly Dictionary<string, Control> _built = new();
    private readonly ContentControl _content = new();

    public SettingsView(IEnumerable<SettingsSection> sections)
    {
        var nav = _nav = new StackPanel { Spacing = 2 };
        var title = new TextBlock
        {
            Text = Atoll.Core.Localization.L.T("settings.title", "Settings"),
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(10, 0, 0, 12),
        }.WithFontSize(UiFont.Title);
        nav.Children.Add(title);
        _navTexts.Add(title);

        foreach (var section in sections)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(IconView.Create(section.Icon, 16));
            var text = new TextBlock { Text = section.Title, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(text);
            _navTexts.Add(text);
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

        var layout = _layout = new Grid { ColumnDefinitions = new ColumnDefinitions("190,*") };
        layout.Children.Add(nav);
        Grid.SetColumn(_content, 1);
        layout.Children.Add(_content);
        Content = layout;
        SetCompact(false);
        SizeChanged += (_, e) =>
        {
            if (_compact != e.NewSize.Width < CompactBelow)
            {
                SetCompact(!_compact);
            }
        };
    }

    /// <summary>Icons only, with the names in tooltips, or icons with names.</summary>
    private void SetCompact(bool compact)
    {
        _compact = compact;
        _layout.ColumnDefinitions[0].Width = new GridLength(compact ? 52 : 190);
        _nav.Margin = compact ? new Thickness(8, 18, 4, 12) : new Thickness(12, 18, 8, 12);
        // The pages have their own margins, made for the wide layout.
        _content.Margin = compact ? new Thickness(-16, 0, 0, 0) : default;
        foreach (var text in _navTexts)
        {
            text.IsVisible = !compact;
        }

        foreach (var (section, button) in _sections)
        {
            ToolTip.SetTip(button, compact ? section.Title : null);
        }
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
    public static Control Create(string data, double size) => Atoll.Sdk.UI.Icons.View(data, size);
}
