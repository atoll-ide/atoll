using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Atoll.App.UI;

/// <summary>An on/off switch without texts.</summary>
public static class IdeSwitch
{
    /// <param name="name">For screen readers.</param>
    public static ToggleSwitch Create(bool on, string name)
    {
        var toggle = new ToggleSwitch
        {
            IsChecked = on,
            OnContent = null,
            OffContent = null,
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, -4, -12, -4), // Fluent leaves room around the switch for its texts
        };
        AutomationProperties.SetName(toggle, name);
        return toggle;
    }
}
