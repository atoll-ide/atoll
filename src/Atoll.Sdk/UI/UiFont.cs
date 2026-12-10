using Avalonia.Controls;
using Avalonia.Controls.Documents;

namespace Atoll.Sdk.UI;

/// <summary>
/// The interface's font sizes, from the theme (they follow the density setting): code and plugins take them
/// from here instead of writing numbers, so nothing stands out from the rest.
/// </summary>
public static class UiFont
{
    /// <summary>Captions, hints, badges (11 at the normal density).</summary>
    public const string Small = "Ide.FontSizeSmall";

    /// <summary>Compact buttons, secondary text, code in panels (12).</summary>
    public const string Medium = "Ide.FontSizeMedium";

    /// <summary>The ordinary text of the interface (13).</summary>
    public const string Normal = "Ide.FontSize";

    /// <summary>A card's or a section's title (14).</summary>
    public const string Large = "Ide.FontSizeLarge";

    /// <summary>A page's title: a settings section, an empty editor (18).</summary>
    public const string Title = "Ide.FontSizeTitle";

    /// <summary>The largest title: the first-run screen, About (20).</summary>
    public const string Display = "Ide.FontSizeDisplay";

    /// <summary>Gives the control (and the text inside it) the theme's size for <paramref name="key"/>.</summary>
    public static T WithFontSize<T>(this T control, string key) where T : Control
    {
        control.Bind(TextElement.FontSizeProperty, control.GetResourceObservable(key));
        return control;
    }
}
