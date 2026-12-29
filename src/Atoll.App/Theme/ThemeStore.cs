using System;
using System.IO;
using System.Text.Json;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using Atoll.Core.Localization;
using Atoll.Core.Settings;

namespace Atoll.App.Theme;

/// <summary>
/// The current theme in %APPDATA%\Atoll	heme.json (loaded on start), the user's own themes
/// (<see cref="ThemeLibrary"/>) and conversion between the file format and <see cref="ThemeColors"/>.
/// </summary>
public static class ThemeStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static string FilePath { get; } = Path.Combine(Atoll.Core.Settings.SettingsStore.Folder, "theme.json");

    /// <summary>Ready-made themes that were built in before 19.11.2026; one in use becomes the user's own.</summary>
    private static readonly string[] FormerPresets = ["Полночь", "Nord", "Роза", "Лес", "Море"];

    public static ThemeLibrary Library { get; } = new(ThemeLibrary.DefaultFolder, ThemePresets.All.Select(p => p.Name).ToList());

    public static (ThemeColors Colors, bool Modified)? Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }

            var file = JsonSerializer.Deserialize<ThemeFile>(File.ReadAllText(FilePath), JsonOptions);
            if (file is null)
            {
                return null;
            }

            var colors = FromFile(file);
            if (FormerPresets.Contains(colors.Name) && !Library.Exists(colors.Name))
            {
                // It is no longer built in: keep it as the user's own theme, exactly as it looks now.
                Library.Save(ToFile(colors));
                Save(colors, modified: false);
                return (colors, false);
            }

            return (colors, file.Modified);
        }
        catch (Exception)
        {
            // A broken file must never prevent the IDE from starting.
            return null;
        }
    }

    public static void Save(ThemeColors c, bool modified)
    {
        try
        {
            Atoll.Core.Settings.SharedJson.WriteWhole(FilePath, Text(c, modified));
        }
        catch (Exception)
        {
            // Best effort: the theme is applied anyway.
        }
    }

    private static string Text(ThemeColors c, bool modified)
    {
        var file = ToFile(c);
        file.Modified = modified;
        return JsonSerializer.Serialize(file, JsonOptions);
    }

    /// <summary>Whether both would be saved the same.</summary>
    public static bool Same(ThemeColors a, bool aModified, ThemeColors b, bool bModified) => Text(a, aModified) == Text(b, bModified);

    /// <summary>The user's own themes, by name.</summary>
    public static List<ThemeColors> LoadCustom() => Library.LoadAll().Select(FromFile).ToList();

    public static ThemeFile ToFile(ThemeColors c)
    {
        var file = ToFileBase(c);
        file.Variable = Hex(c.VariableColor);
        file.Property = Hex(c.PropertyColor);
        file.Parameter = Hex(c.ParameterColor);
        file.Tag = Hex(c.TagColor);
        file.Attribute = Hex(c.AttributeColor);
        file.TokenColors = c.TokenColors?.ToList();
        file.SemanticColors = c.SemanticColors?.ToList();
        file.SemanticHighlighting = c.SemanticHighlighting;
        return file;
    }

    private static string? Hex(Color? color) => color is { } c ? ColorHex.ToHex(c) : null;

    private static Color? ParseOrNull(string? hex) => ColorHex.TryParse(hex, out var c) ? c : null;

    private static ThemeFile ToFileBase(ThemeColors c) => new()
    {
        Name = c.Name,
        Background = ColorHex.ToHex(c.Background),
        Text = ColorHex.ToHex(c.Text),
        Accent = ColorHex.ToHex(c.Accent),
        Keyword = ColorHex.ToHex(c.KeywordColor),
        String = ColorHex.ToHex(c.StringColor),
        Comment = ColorHex.ToHex(c.CommentColor),
        Function = ColorHex.ToHex(c.FunctionColor),
        Type = ColorHex.ToHex(c.TypeColor),
        Number = ColorHex.ToHex(c.NumberColor),
        Radius = c.Radius,
        Gap = c.Gap,
        Density = c.Density,
    };

    /// <summary>
    /// The built-in themes are saved by name, and the name is in the UI language of the time: "Тёмная" saved in
    /// Russian is "Dark" after switching to English (and back), so the thumbnail still shows it as current.
    /// </summary>
    private static string BuiltInName(string name) => name switch
    {
        "Dark" or "Тёмная" => ThemePresets.Dark.Name,
        "Light" or "Светлая" => ThemePresets.Light.Name,
        _ => name,
    };

    public static ThemeColors FromFile(ThemeFile file)
    {
        var d = ThemePresets.Dark;
        return new ThemeColors
        {
            Name = string.IsNullOrWhiteSpace(file.Name) ? L.T("theme.custom", "Custom") : BuiltInName(file.Name.Trim()),
            Background = ParseOr(file.Background, d.Background),
            Text = ParseOr(file.Text, d.Text),
            Accent = ParseOr(file.Accent, d.Accent),
            KeywordColor = ParseOr(file.Keyword, d.KeywordColor),
            StringColor = ParseOr(file.String, d.StringColor),
            CommentColor = ParseOr(file.Comment, d.CommentColor),
            FunctionColor = ParseOr(file.Function, d.FunctionColor),
            TypeColor = ParseOr(file.Type, d.TypeColor),
            NumberColor = ParseOr(file.Number, d.NumberColor),
            Radius = Math.Clamp(file.Radius, 0, 24),
            Gap = Math.Clamp(file.Gap, 0, 20),
            Density = UiDensity.Clamp(file.Density),
            VariableColor = ParseOrNull(file.Variable),
            PropertyColor = ParseOrNull(file.Property),
            ParameterColor = ParseOrNull(file.Parameter),
            TagColor = ParseOrNull(file.Tag),
            AttributeColor = ParseOrNull(file.Attribute),
            TokenColors = file.TokenColors is { Count: > 0 } rules ? rules : null,
            SemanticColors = file.SemanticColors is { Count: > 0 } semantic ? semantic : null,
            SemanticHighlighting = file.SemanticHighlighting,
        };
    }

    private static Color ParseOr(string? hex, Color fallback) =>
        ColorHex.TryParse(hex, out var c) ? c : fallback;
}

public static class ColorHex
{
    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>Accepts "#RRGGBB" or "RRGGBB". Shorter input (still being typed) is rejected.</summary>
    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var s = text.Trim();
        if (!s.StartsWith('#'))
        {
            s = "#" + s;
        }

        return s.Length == 7 && Color.TryParse(s, out color);
    }
}
