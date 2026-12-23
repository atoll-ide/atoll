using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>A plugin in the lists of the plugins page: name, version, two lines of the description ("More" shows the rest), its state and buttons.</summary>
public static class PluginCard
{
    private const int ShortLines = 2;

    /// <param name="id">What the open state is kept under: the lists are rebuilt on every change.</param>
    /// <param name="expanded">Ids of the cards whose whole description is shown.</param>
    /// <param name="below">Shown under the description (the state, a language server), or null.</param>
    public static Control Create(string id, string name, string version, string description, ISet<string> expanded, Control actions, Control? below = null)
    {
        var title = new WrapPanel { ItemSpacing = 8 };
        title.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }.WithFontSize(UiFont.Large));
        if (version.Length > 0)
        {
            title.Children.Add(new TextBlock { Text = version, VerticalAlignment = VerticalAlignment.Center, Classes = { "caption" } });
        }

        var info = new StackPanel { Spacing = 4 };
        info.Children.Add(title);
        if (description.Length > 0)
        {
            AddDescription(info, id, description, expanded);
        }

        if (below is not null)
        {
            info.Children.Add(below);
        }

        actions.VerticalAlignment = VerticalAlignment.Top;
        return new Border { Classes = { "surface" }, Padding = new Thickness(14, 12), Child = new SideBySide(info, actions) };
    }

    private static void AddDescription(Panel info, string id, string description, ISet<string> expanded)
    {
        var text = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis };
        var more = new Button { Classes = { "flat", "small" }, Margin = new Thickness(-8, 0, 0, 0), IsVisible = false };

        void Show()
        {
            var open = expanded.Contains(id);
            text.MaxLines = open ? 0 : ShortLines;
            more.Content = open ? L.T("banner.less", "Hide") : L.T("banner.more", "More");
        }

        more.Click += (_, _) =>
        {
            if (!expanded.Remove(id))
            {
                expanded.Add(id);
            }

            Show();
        };
        // Whether two lines are enough depends on the width.
        text.SizeChanged += (_, _) => more.IsVisible = expanded.Contains(id) || text.TextLayout.TextLines.Any(l => l.HasCollapsed);
        Show();
        info.Children.Add(text);
        info.Children.Add(more);
    }

    /// <summary>An on/off switch without texts; the name is for screen readers.</summary>
    public static ToggleSwitch Switch(bool on, string name)
    {
        var toggle = new ToggleSwitch { IsChecked = on, OnContent = null, OffContent = null, MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, -4, -12, -4), // Fluent leaves room around the switch for its texts
        };
        Avalonia.Automation.AutomationProperties.SetName(toggle, name);
        return toggle;
    }
}
