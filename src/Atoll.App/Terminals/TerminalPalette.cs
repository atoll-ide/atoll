using Avalonia.Media;
using Atoll.App.Theme;

namespace Atoll.App.Terminals;

/// <summary>
/// The 16 ANSI colors, derived from the theme like the rest of the UI: the same OKLCH lightness
/// and chroma for every hue, so red, green and blue look equally bright and fit the background.
/// Background (0) and text (15) are the island and text colors of the theme.
/// </summary>
public static class TerminalPalette
{
    // OKLCH hues of red, green, yellow, blue, magenta, cyan.
    private static readonly double[] Hues = { 25, 145, 90, 258, 330, 200 };

    public static Color[] Build(DerivedPalette p)
    {
        var colors = new Color[16];
        double normalL, brightL, chroma;
        if (p.IsDark)
        {
            (normalL, brightL, chroma) = (0.70, 0.80, 0.13);
        }
        else
        {
            (normalL, brightL, chroma) = (0.50, 0.58, 0.15);
        }

        for (var i = 0; i < Hues.Length; i++)
        {
            // Yellow looks muddy at the same lightness, so it gets a bit more.
            var lift = i == 2 ? 0.08 : 0;
            colors[1 + i] = Oklch.ToColor(normalL + lift, chroma, Hues[i]);
            colors[9 + i] = Oklch.ToColor(brightL + lift, chroma, Hues[i]);
        }

        // The terminal control paints the default background with color 0 and the default
        // text with color 15 (checked on a screenshot), so these two are the island and the text.
        // "White" (7) stays a step away from the text towards the background.
        colors[0] = p.IslandBg;
        colors[8] = p.TextMuted;
        colors[15] = p.Text;
        colors[7] = Oklch.ShiftLightness(p.Text, p.IsDark ? -0.10 : +0.15);

        return colors;
    }
}
