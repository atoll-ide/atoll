using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Plugins;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>A plugin's icon in a rounded box: its line drawing or its letters, in the theme's colors.</summary>
public static class PluginIconView
{
    /// <param name="icon">The "icon" of plugin.json (see <see cref="PluginIcon"/>); anything else gives the common plugin icon.</param>
    public static Border Create(string icon, string name, double size)
    {
        var box = new Border { Classes = { "pluginIcon" }, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        if (PluginIcon.IsLetters(icon))
        {
            // Scaled to the box: three letters and one take the same place at any density.
            box.Child = new Viewbox
            {
                MaxHeight = size * 0.42,
                MaxWidth = size * 0.68,
                Child = new TextBlock { Text = icon.Trim(), FontWeight = FontWeight.SemiBold, Classes = { "muted" } },
            };
            AvoidReading(box);
            return box;
        }

        box.Child = Drawing(PluginIcon.IsPath(icon) ? icon : Icons.Plugins, size * 0.56);
        AvoidReading(box);
        return box;
    }

    private static Control Drawing(string data, double size)
    {
        try
        {
            return Icons.View(data, size);
        }
        catch (Exception e) when (e is FormatException or ArgumentException or OverflowException or IndexOutOfRangeException or InvalidOperationException)
        {
            return Icons.View(Icons.Plugins, size); // not a drawing after all
        }
    }

    /// <summary>The name is next to the icon: a screen reader does not need "C sharp" twice.</summary>
    private static void AvoidReading(Control box) =>
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(box, Avalonia.Automation.AccessibilityView.Raw);
}
