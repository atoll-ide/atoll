using System;
using Avalonia.Media;

namespace Atoll.App.Theme;

/// <summary>
/// OKLCH &lt;-&gt; sRGB conversion and WCAG contrast helpers.
/// OKLCH is used because equal steps in lightness look equal to the eye,
/// so "a bit darker than the background" means the same thing for any hue.
/// </summary>
public static class Oklch
{
    /// <summary>
    /// Converts OKLCH to an sRGB color. If the color is outside the sRGB gamut,
    /// chroma is reduced step by step until it fits.
    /// </summary>
    /// <param name="lightness">0..1</param>
    /// <param name="chroma">0..~0.37</param>
    /// <param name="hueDegrees">0..360</param>
    public static Color ToColor(double lightness, double chroma, double hueDegrees, byte alpha = 255)
    {
        lightness = Math.Clamp(lightness, 0, 1);
        chroma = Math.Max(0, chroma);

        for (var i = 0; i < 32; i++)
        {
            var (r, g, b) = ToLinearSrgb(lightness, chroma, hueDegrees);
            if (InGamut(r) && InGamut(g) && InGamut(b))
            {
                return FromLinear(r, g, b, alpha);
            }

            chroma *= 0.9;
        }

        var (gr, gg, gb) = ToLinearSrgb(lightness, 0, hueDegrees);
        return FromLinear(gr, gg, gb, alpha);
    }

    /// <summary>Converts an sRGB color to OKLCH (lightness 0..1, chroma, hue in degrees).</summary>
    public static (double L, double C, double H) FromColor(Color color)
    {
        var r = Decode(color.R);
        var g = Decode(color.G);
        var b = Decode(color.B);

        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);

        var lightness = 0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s;
        var a = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s;
        var bb = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s;

        var chroma = Math.Sqrt(a * a + bb * bb);
        var hue = Math.Atan2(bb, a) * 180.0 / Math.PI;
        if (hue < 0)
        {
            hue += 360;
        }

        return (lightness, chroma, hue);
    }

    /// <summary>Returns the same color with lightness shifted by <paramref name="delta"/>.</summary>
    public static Color ShiftLightness(Color color, double delta)
    {
        var (l, c, h) = FromColor(color);
        return ToColor(l + delta, c, h, color.A);
    }

    /// <summary>WCAG 2.x contrast ratio between two colors (1..21).</summary>
    public static double ContrastRatio(Color a, Color b)
    {
        var la = RelativeLuminance(a);
        var lb = RelativeLuminance(b);
        var lighter = Math.Max(la, lb);
        var darker = Math.Min(la, lb);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static double RelativeLuminance(Color c)
    {
        return 0.2126 * Decode(c.R) + 0.7152 * Decode(c.G) + 0.0722 * Decode(c.B);
    }

    private static (double R, double G, double B) ToLinearSrgb(double l, double c, double hueDegrees)
    {
        var h = hueDegrees * Math.PI / 180.0;
        var a = c * Math.Cos(h);
        var b = c * Math.Sin(h);

        var l_ = l + 0.3963377774 * a + 0.2158037573 * b;
        var m_ = l - 0.1055613458 * a - 0.0638541728 * b;
        var s_ = l - 0.0894841775 * a - 1.2914855480 * b;

        var l3 = l_ * l_ * l_;
        var m3 = m_ * m_ * m_;
        var s3 = s_ * s_ * s_;

        return (
            +4.0767416621 * l3 - 3.3077115913 * m3 + 0.2309699292 * s3,
            -1.2684380046 * l3 + 2.6097574011 * m3 - 0.3413193965 * s3,
            -0.0041960863 * l3 - 0.7034186147 * m3 + 1.7076147010 * s3);
    }

    private static bool InGamut(double v) => v >= -0.0001 && v <= 1.0001;

    private static Color FromLinear(double r, double g, double b, byte alpha)
    {
        return Color.FromArgb(alpha, Encode(r), Encode(g), Encode(b));
    }

    private static byte Encode(double linear)
    {
        linear = Math.Clamp(linear, 0, 1);
        var v = linear <= 0.0031308
            ? 12.92 * linear
            : 1.055 * Math.Pow(linear, 1.0 / 2.4) - 0.055;
        return (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
    }

    private static double Decode(byte channel)
    {
        var v = channel / 255.0;
        return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }
}
