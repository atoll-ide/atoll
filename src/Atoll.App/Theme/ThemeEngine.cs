using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Atoll.Core.Settings;
using Atoll.Core.Localization;

namespace Atoll.App.Theme;

/// <summary>All colors the UI uses, derived from <see cref="ThemeColors"/>.</summary>
public sealed record DerivedPalette(
    bool IsDark,
    Color WindowBg,
    Color IslandBg,
    Color Surface2,
    Color Border,
    Color Text,
    Color TextMuted,
    Color Accent,
    Color Selection,
    double TextContrast,
    double MutedContrast);

public static class ThemeEngine
{
    /// <summary>
    /// Derives the full UI palette from the three base colors.
    /// Rules (in OKLCH lightness, so they look the same for any hue):
    /// window background is a bit darker than the islands, borders and hover
    /// surfaces move away from the background, muted text is text mixed towards the background.
    /// </summary>
    /// <summary>A theme with this background is a dark one (OKLCH lightness below 0.6).</summary>
    public static bool IsDark(Color background) => Oklch.FromColor(background).L < 0.6;

    /// <param name="highContrast">A Windows contrast theme: borders and muted text in the full text color, one background.</param>
    public static DerivedPalette Derive(ThemeColors c, bool highContrast = false)
    {
        var (bgL, bgC, bgH) = Oklch.FromColor(c.Background);
        var isDark = bgL < 0.6;

        var windowBg = Oklch.ToColor(bgL - (isDark ? 0.035 : 0.045), bgC, bgH);
        var surface2 = Oklch.ToColor(bgL + (isDark ? 0.03 : -0.03), bgC, bgH);
        var border = Oklch.ToColor(bgL + (isDark ? 0.07 : -0.09), bgC, bgH);

        var (textL, textC, textH) = Oklch.FromColor(c.Text);
        var muted = Oklch.ToColor(textL + (bgL - textL) * 0.4, textC, textH);

        if (highContrast)
        {
            (windowBg, border, muted) = (c.Background, c.Text, c.Text);
        }

        var selection = Color.FromArgb(0x55, c.Accent.R, c.Accent.G, c.Accent.B);

        return new DerivedPalette(
            isDark,
            windowBg,
            c.Background,
            surface2,
            border,
            c.Text,
            muted,
            c.Accent,
            selection,
            Oklch.ContrastRatio(c.Text, c.Background),
            Oklch.ContrastRatio(muted, c.Background));
    }

    // Last value written for every resource key. Writing a resource restyles every control
    // that uses it, so unchanged values are skipped (dragging a syntax color touches no UI resource).
    private static readonly Dictionary<string, object> AppliedValues = new();

    /// <summary>Pushes the palette into application resources (controls use DynamicResource).</summary>
    public static DerivedPalette Apply(Application app, ThemeColors c, bool highContrast = false)
    {
        var p = Derive(c, highContrast);
        var res = app.Resources;

        SetBrush(res, "Ide.WindowBg", p.WindowBg);
        SetBrush(res, "Ide.IslandBg", p.IslandBg);
        SetBrush(res, "Ide.Surface2", p.Surface2);
        SetBrush(res, "Ide.Border", p.Border);
        SetBrush(res, "Ide.Text", p.Text);
        SetBrush(res, "Ide.TextMuted", p.TextMuted);
        SetBrush(res, "Ide.Accent", p.Accent);
        SetBrush(res, "Ide.AccentSoft", Color.FromArgb(0x30, p.Accent.R, p.Accent.G, p.Accent.B)); // where a dragged tab goes
        SetBrush(res, "Ide.MatchBg", p.Selection);
        SetBrush(res, "Ide.Error", Color.Parse(p.IsDark ? "#F48771" : "#C72E2E")); // as the deleted-lines mark

        SetValue(res, "Ide.IslandRadius", new CornerRadius(c.Radius));
        // Inner parts (buttons, rows, inputs) a little less round than the islands: 6 → 4, 10 → 6.
        SetValue(res, "Ide.InnerRadius", new CornerRadius(Math.Round(c.Radius * 0.6)));
        SetValue(res, "Ide.IslandMargin", new Thickness(c.Gap / 2));
        ApplyDensity(res, UiDensity.For(c.Density));

        // Menus (the project menu, context menus) in the islands' colors instead of Fluent's: the theme
        // looks these keys up in the application resources first.
        SetBrush(res, "MenuFlyoutPresenterBackground", p.IslandBg);
        SetBrush(res, "MenuFlyoutPresenterBorderBrush", p.Border);
        SetBrush(res, "MenuFlyoutItemBackground", Colors.Transparent);
        SetBrush(res, "MenuFlyoutItemBackgroundPointerOver", p.Surface2);
        SetBrush(res, "MenuFlyoutItemBackgroundPressed", p.Surface2);
        SetBrush(res, "MenuFlyoutItemForeground", p.Text);
        SetBrush(res, "MenuFlyoutItemForegroundPointerOver", p.Text);
        SetBrush(res, "MenuFlyoutItemForegroundPressed", p.Text);
        SetBrush(res, "MenuFlyoutItemForegroundDisabled", p.TextMuted);
        SetBrush(res, "MenuFlyoutItemKeyboardAcceleratorTextForeground", p.TextMuted);
        SetBrush(res, "MenuFlyoutItemKeyboardAcceleratorTextForegroundPointerOver", p.TextMuted);
        SetBrush(res, "MenuFlyoutItemKeyboardAcceleratorTextForegroundPressed", p.TextMuted);
        SetValue(res, "MenuFlyoutPresenterThemePadding", new Thickness(4));
        SetValue(res, "MenuFlyoutItemThemePadding", new Thickness(10, 5, 12, 5));
        // Separators: a thin line in the border color with a little air, not Fluent's bright full-width bar.
        SetBrush(res, "SeparatorBackground", p.Border);
        SetValue(res, "MenuFlyoutSeparatorThemePadding", new Thickness(6, 3));
        SetBrush(res, "MenuFlyoutSubItemChevron", p.TextMuted);
        SetBrush(res, "MenuFlyoutSubItemChevronPointerOver", p.Text);
        SetBrush(res, "MenuFlyoutSubItemChevronPressed", p.Text);
        SetBrush(res, "MenuFlyoutSubItemChevronSubMenuOpened", p.Text);

        // Text fields: the same surface when focused (Fluent turns it black or white) and a thin accent line.
        SetBrush(res, "TextControlBackground", p.Surface2);
        SetBrush(res, "TextControlBorderBrush", p.Border);
        SetBrush(res, "TextControlBorderBrushPointerOver", p.Border);
        SetBrush(res, "TextControlForeground", p.Text);
        SetBrush(res, "TextControlForegroundPointerOver", p.Text);
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            SetBrush(res, "TextControlPlaceholderForeground" + state, p.TextMuted);
        }

        SetValue(res, "TextControlPlaceholderOpacity", 1.0); // Fluent makes the hint half transparent on top of its color: too pale to read
        SetBrush(res, "TextControlBackgroundFocused", p.Surface2);
        SetBrush(res, "TextControlBackgroundPointerOver", p.Surface2);
        SetBrush(res, "TextControlBorderBrushFocused", p.Accent);
        SetBrush(res, "TextControlForegroundFocused", p.Text);
        SetValue(res, "TextControlBorderThemeThicknessFocused", new Thickness(1));
        SetValue(res, "OverlayCornerRadius", new CornerRadius(Math.Max(4, c.Radius - 2)));

        // Fluent controls (sliders, toggles) pick up the accent from here where they use DynamicResource.
        SetValue(res, "SystemAccentColor", p.Accent);
        // Fluent's hover and press shades of the accent: from our accent, not Windows' (they stayed grey-blue).
        SetValue(res, "SystemAccentColorLight1", Mix(p.Accent, Colors.White, 0.15));
        SetValue(res, "SystemAccentColorLight2", Mix(p.Accent, Colors.White, 0.30));
        SetValue(res, "SystemAccentColorLight3", Mix(p.Accent, Colors.White, 0.45));
        SetValue(res, "SystemAccentColorDark1", Mix(p.Accent, Colors.Black, 0.15));
        SetValue(res, "SystemAccentColorDark2", Mix(p.Accent, Colors.Black, 0.30));
        SetValue(res, "SystemAccentColorDark3", Mix(p.Accent, Colors.Black, 0.45));

        // Check boxes: an accent box with a dark check, a little lighter under the pointer; empty — a muted frame.
        var accentHover = Mix(p.Accent, p.IsDark ? Colors.White : Colors.Black, 0.12);
        foreach (var (state, fill) in new[] { ("", p.Accent), ("PointerOver", accentHover), ("Pressed", accentHover) })
        {
            SetBrush(res, "CheckBoxCheckBackgroundFillChecked" + state, fill);
            SetBrush(res, "CheckBoxCheckBackgroundStrokeChecked" + state, fill);
            SetBrush(res, "CheckBoxCheckGlyphForegroundChecked" + state, p.WindowBg);
            SetBrush(res, "CheckBoxCheckBackgroundFillIndeterminate" + state, fill);
            SetBrush(res, "CheckBoxCheckBackgroundStrokeIndeterminate" + state, fill);
            SetBrush(res, "CheckBoxCheckGlyphForegroundIndeterminate" + state, p.WindowBg);
            SetBrush(res, "CheckBoxCheckBackgroundStrokeUnchecked" + state, state.Length == 0 ? p.TextMuted : p.Text);
            SetBrush(res, "CheckBoxCheckBackgroundFillUnchecked" + state, state.Length == 0 ? Colors.Transparent : p.Surface2);
        }

        // Switches: the accent when on, a muted frame when off.
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            SetBrush(res, "ToggleSwitchFillOn" + state, state.Length == 0 ? p.Accent : Mix(p.Accent, Colors.White, 0.15));
            SetBrush(res, "ToggleSwitchStrokeOn" + state, state.Length == 0 ? p.Accent : Mix(p.Accent, Colors.White, 0.15));
            SetBrush(res, "ToggleSwitchKnobFillOn" + state, p.WindowBg);
            SetBrush(res, "ToggleSwitchFillOff" + state, state.Length == 0 ? Colors.Transparent : p.Border);
            SetBrush(res, "ToggleSwitchStrokeOff" + state, state.Length == 0 ? p.TextMuted : p.Text);
            SetBrush(res, "ToggleSwitchKnobFillOff" + state, state.Length == 0 ? p.TextMuted : p.Text);
        }

        var variant = p.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        if (app.RequestedThemeVariant != variant)
        {
            app.RequestedThemeVariant = variant;
        }

        return p;
    }

    /// <summary>
    /// Font sizes, row heights and paddings of the interface. Controls take them as DynamicResource;
    /// the editor and the terminal keep their own font size.
    /// </summary>
    private static void ApplyDensity(IResourceDictionary res, DensityMetrics m)
    {
        SetValue(res, "Ide.FontSize", m.FontSize);
        SetValue(res, "Ide.FontSizeSmall", m.SmallFontSize);
        SetValue(res, "Ide.FontSizeMedium", m.MediumFontSize);
        SetValue(res, "Ide.FontSizeLarge", m.LargeFontSize);
        // Titles: a settings page, the first-run screen. Derived from the base size, so the density moves them too.
        SetValue(res, "Ide.FontSizeTitle", m.FontSize + 5);
        SetValue(res, "Ide.FontSizeDisplay", m.FontSize + 7);
        // Fluent's own controls (list rows, buttons, menus, popups) and tooltips: the interface's sizes, not Fluent's 14.
        SetValue(res, "ControlContentThemeFontSize", m.FontSize);
        SetValue(res, "ToolTipContentThemeFontSize", m.MediumFontSize);
        SetValue(res, "Ide.RowHeight", m.RowHeight);
        SetValue(res, "Ide.SearchRowHeight", m.SearchRowHeight);
        SetValue(res, "Ide.PaletteRowHeight", m.PaletteRowHeight);
        SetValue(res, "Ide.WindowButtonHeight", m.WindowButtonHeight);
        SetValue(res, "Ide.InputMinHeight", 30 + m.PaddingDelta * 2);

        Thickness Pad(double left, double vertical, double right = -1) =>
            new(left, UiDensity.Pad(vertical, m), right < 0 ? left : right, UiDensity.Pad(vertical, m));

        SetValue(res, "Ide.Pad.TopBar", new Thickness(8, UiDensity.Pad(4, m), 4, UiDensity.Pad(4, m)));
        SetValue(res, "Ide.Pad.Flat", Pad(10, 5));
        SetValue(res, "Ide.Pad.SideTab", Pad(10, 4));
        SetValue(res, "Ide.Pad.Input", Pad(8, 5));
        SetValue(res, "Ide.Pad.Option", Pad(6, 3));
        SetValue(res, "Ide.Pad.Small", Pad(8, 3));
        SetValue(res, "Ide.Pad.Chip", Pad(10, 5));
        SetValue(res, "Ide.Pad.SearchBox", Pad(14, 5));
        SetValue(res, "Ide.Pad.Palette", Pad(10, 7));
        SetValue(res, "Ide.Pad.Tab", Pad(10, 5, 4));
    }

    /// <summary><paramref name="a"/> moved toward <paramref name="b"/> by <paramref name="amount"/> (0..1).</summary>
    private static Color Mix(Color a, Color b, double amount) => Color.FromArgb(a.A,
        (byte)Math.Round(a.R + (b.R - a.R) * amount),
        (byte)Math.Round(a.G + (b.G - a.G) * amount),
        (byte)Math.Round(a.B + (b.B - a.B) * amount));

    private static void SetBrush(IResourceDictionary res, string key, Color color)
    {
        if (AppliedValues.TryGetValue(key, out var old) && old is Color oldColor && oldColor == color)
        {
            return;
        }

        AppliedValues[key] = color;
        res[key] = new SolidColorBrush(color);
    }

    private static void SetValue(IResourceDictionary res, string key, object value)
    {
        if (AppliedValues.TryGetValue(key, out var old) && old.Equals(value))
        {
            return;
        }

        AppliedValues[key] = value;
        res[key] = value;
    }

    /// <summary>Generates background, text and accent from slider values.</summary>
    public static (Color Background, Color Text, Color Accent) Generate(GeneratorSettings s)
    {
        var sat = Math.Clamp(s.Saturation, 0, 1);
        var contrast = Math.Clamp(s.Contrast, 0, 1);

        var neutralChroma = 0.045 * sat;
        var textChroma = neutralChroma * 0.3;
        var accentChroma = 0.06 + 0.12 * sat;

        double backgroundL, textL, accentL;
        if (s.Dark)
        {
            backgroundL = 0.235 - 0.06 * contrast;
            textL = 0.82 + 0.15 * contrast;
            accentL = 0.72;
        }
        else
        {
            backgroundL = 0.99;
            textL = 0.32 - 0.17 * contrast;
            accentL = 0.56;
        }

        return (
            Oklch.ToColor(backgroundL, neutralChroma, s.Hue),
            Oklch.ToColor(textL, textChroma, s.Hue),
            Oklch.ToColor(accentL, accentChroma, s.AccentHue));
    }

    public static string ContrastGrade(double ratio) => ratio switch
    {
        >= 7 => "AAA",
        >= 4.5 => "AA",
        >= 3 => L.T("theme.contrast.aaLarge", "AA for large text only"),
        _ => L.T("theme.contrast.insufficient", "insufficient")
    };
}
