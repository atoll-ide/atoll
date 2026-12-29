using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Atoll.Core.Localization;

namespace Atoll.Core.Settings;

/// <summary>
/// A VS Code color theme (<c>*-color-theme.json</c>): JSON with comments, maybe an <c>include</c> of a
/// base theme, workbench <c>colors</c> and TextMate <c>tokenColors</c>. Only reads what we use.
/// </summary>
public sealed class VsCodeTheme
{
    private static readonly JsonDocumentOptions Options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public string Name { get; private set; } = "";

    /// <summary>"dark", "light", "hc" (high contrast) or "" if the file does not say.</summary>
    public string Type { get; private set; } = "";

    /// <summary>Workbench colors as written ("#RRGGBB", "#RRGGBBAA", "#RGB").</summary>
    public Dictionary<string, string> Colors { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Token rules, one scope each, in file order (base theme first).</summary>
    public List<TokenRule> Rules { get; } = new();

    /// <summary>The <c>semanticTokenColors</c>: a selector ("parameter", "variable.readonly:python") in place of the scope.</summary>
    public List<TokenRule> SemanticColors { get; } = new();

    public bool? SemanticHighlighting { get; private set; }

    /// <summary>The foreground of the rule without a scope (the default text color), if any.</summary>
    public string? DefaultForeground { get; private set; }

    /// <summary>True if the text looks like a VS Code theme rather than one of ours.</summary>
    public static bool Looks(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object &&
        (root.TryGetProperty("tokenColors", out _) || root.TryGetProperty("colors", out _) ||
         root.TryGetProperty("include", out _));

    public static JsonDocument ParseJson(string text) => JsonDocument.Parse(text, Options);

    /// <exception cref="InvalidDataException">Not a theme we can read (with a message for the user).</exception>
    public static VsCodeTheme Load(string path)
    {
        var theme = new VsCodeTheme();
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidDataException(L.T("vstheme.notAPath", "not a file path: {0}", path));
        }

        theme.Read(full, depth: 0);
        if (theme.Rules.Count == 0 && theme.Colors.Count == 0)
        {
            throw new InvalidDataException(L.T("vstheme.empty", "the file has neither colors nor highlighting rules"));
        }

        return theme;
    }

    private void Read(string path, int depth)
    {
        if (depth > 8)
        {
            throw new InvalidDataException(L.T("vstheme.cycle", "the themes include each other in a circle"));
        }

        JsonDocument document;
        try
        {
            document = ParseJson(File.ReadAllText(path));
        }
        catch (JsonException e)
        {
            throw new InvalidDataException(L.T("vstheme.notJson", "{0}: not JSON ({1})", Path.GetFileName(path), e.Message));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Every problem with the file comes out as one kind of error, with words for the user.
            throw new InvalidDataException(L.T("vstheme.unreadable", "{0}: could not read it ({1})", Path.GetFileName(path), e.Message));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(L.T("vstheme.notTheme", "{0}: not a VS Code theme", Path.GetFileName(path)));
            }

            // The base theme first: this file's colors and rules override it.
            if (root.TryGetProperty("include", out var include) && include.ValueKind == JsonValueKind.String &&
                include.GetString() is { Length: > 0 } relative)
            {
                string basePath;
                try
                {
                    basePath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, relative));
                }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    throw new InvalidDataException(L.T("vstheme.baseNotAPath", "the base theme “{0}” is not a file path", relative));
                }

                Read(basePath, depth + 1);
            }

            if (root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
            {
                Name = name.GetString() ?? Name;
            }

            if (root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
            {
                Type = type.GetString() ?? Type;
            }

            if (root.TryGetProperty("colors", out var colors) && colors.ValueKind == JsonValueKind.Object)
            {
                foreach (var color in colors.EnumerateObject())
                {
                    if (color.Value.ValueKind == JsonValueKind.String && color.Value.GetString() is { } value)
                    {
                        Colors[color.Name] = value;
                    }
                }
            }

            if (root.TryGetProperty("semanticHighlighting", out var semantic) && semantic.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                SemanticHighlighting = semantic.GetBoolean();
            }

            if (root.TryGetProperty("semanticTokenColors", out var semanticColors) && semanticColors.ValueKind == JsonValueKind.Object)
            {
                ReadSemanticRules(semanticColors);
            }

            if (root.TryGetProperty("tokenColors", out var tokens))
            {
                if (tokens.ValueKind == JsonValueKind.String)
                {
                    throw new InvalidDataException(L.T("vstheme.tmTheme", "highlighting rules in the .tmTheme format are not supported yet"));
                }

                if (tokens.ValueKind == JsonValueKind.Array)
                {
                    ReadRules(tokens);
                }
            }
        }
    }

    /// <summary>"type.modifier:language" with a color, or with { foreground, fontStyle, bold, italic… }.</summary>
    private void ReadSemanticRules(JsonElement colors)
    {
        foreach (var rule in colors.EnumerateObject())
        {
            if (rule.Value.ValueKind == JsonValueKind.String)
            {
                SemanticColors.Add(new TokenRule(rule.Name, rule.Value.GetString()));
                continue;
            }

            if (rule.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var foreground = rule.Value.TryGetProperty("foreground", out var fg) && fg.ValueKind == JsonValueKind.String ? fg.GetString() : null;
            var style = rule.Value.TryGetProperty("fontStyle", out var fs) && fs.ValueKind == JsonValueKind.String ? fs.GetString() : null;
            var flags = new[] { "bold", "italic", "underline", "strikethrough" }
                .Where(f => rule.Value.TryGetProperty(f, out var on) && on.ValueKind == JsonValueKind.True).ToList();
            if (flags.Count > 0)
            {
                style = string.Join(' ', flags.Prepend(style).Where(s => !string.IsNullOrEmpty(s)).Distinct());
            }

            if (foreground is not null || style is not null)
            {
                SemanticColors.Add(new TokenRule(rule.Name, foreground, style));
            }
        }
    }

    private void ReadRules(JsonElement tokens)
    {
        foreach (var rule in tokens.EnumerateArray())
        {
            if (rule.ValueKind != JsonValueKind.Object || !rule.TryGetProperty("settings", out var settings) ||
                settings.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var foreground = settings.TryGetProperty("foreground", out var fg) && fg.ValueKind == JsonValueKind.String
                ? fg.GetString()
                : null;
            var fontStyle = settings.TryGetProperty("fontStyle", out var fs) && fs.ValueKind == JsonValueKind.String
                ? fs.GetString()
                : null;

            var scopes = new List<string>();
            if (rule.TryGetProperty("scope", out var scope))
            {
                if (scope.ValueKind == JsonValueKind.String)
                {
                    scopes.AddRange((scope.GetString() ?? "").Split(','));
                }
                else if (scope.ValueKind == JsonValueKind.Array)
                {
                    scopes.AddRange(scope.EnumerateArray()
                        .Where(s => s.ValueKind == JsonValueKind.String)
                        .SelectMany(s => (s.GetString() ?? "").Split(',')));
                }
            }

            scopes = scopes.Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            if (scopes.Count == 0)
            {
                // The rule for everything: its foreground is the default text color.
                if (foreground is not null)
                {
                    DefaultForeground = foreground;
                }

                continue;
            }

            if (foreground is null && fontStyle is null)
            {
                continue;
            }

            foreach (var s in scopes)
            {
                Rules.Add(new TokenRule(s, foreground, fontStyle));
            }
        }
    }

    /// <summary>
    /// "#RGB", "#RGBA", "#RRGGBB" or "#RRGGBBAA" as an opaque "#RRGGBB": a translucent color is mixed
    /// with <paramref name="background"/> the way it would be drawn. Null if it is not a color.
    /// </summary>
    public static string? Opaque(string? color, string background = "#000000")
    {
        if (!TryParse(color, out var r, out var g, out var b, out var a))
        {
            return null;
        }

        if (a < 255 && TryParse(background, out var br, out var bg, out var bb, out _))
        {
            r = Mix(r, br, a);
            g = Mix(g, bg, a);
            b = Mix(b, bb, a);
        }

        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static int Mix(int fore, int back, int alpha) => (int)Math.Round((fore * alpha + back * (255 - alpha)) / 255.0);

    private static bool TryParse(string? text, out int r, out int g, out int b, out int a)
    {
        r = g = b = 0;
        a = 255;
        var s = text?.Trim();
        if (s is null || !s.StartsWith('#'))
        {
            return false;
        }

        s = s[1..];
        if (s.Length is 3 or 4)
        {
            s = string.Concat(s.Select(c => new string(c, 2)));
        }

        if (s.Length is not (6 or 8) || !int.TryParse(s[..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            return false;
        }

        r = (rgb >> 16) & 0xFF;
        g = (rgb >> 8) & 0xFF;
        b = rgb & 0xFF;
        if (s.Length == 8)
        {
            if (!int.TryParse(s[6..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Saturated and neither too dark nor too light (HSV), so it stands out as an accent.</summary>
    public static bool IsColorful(string color)
    {
        if (!TryParse(color, out var r, out var g, out var b, out _))
        {
            return false;
        }

        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var saturation = max == 0 ? 0 : (max - min) / (double)max;
        return saturation >= 0.35 && max >= 90;
    }

    /// <summary>The first of these workbench colors the theme sets, made opaque over the background.</summary>
    public string? Color(string background, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (Colors.TryGetValue(key, out var value) && Opaque(value, background) is { } color)
            {
                return color;
            }
        }

        return null;
    }

    /// <summary>
    /// Our theme from this one: background, text and accent from the workbench colors, every token rule
    /// kept (colors made opaque), and the group colors taken from the rules.
    /// </summary>
    /// <param name="light">From the extension's description (uiTheme), for a file that does not say.</param>
    public ThemeFile ToThemeFile(string fallbackName, bool? light = null)
    {
        var dark = Type.ToLowerInvariant() switch
        {
            "light" or "hclight" or "hc-light" or "vs" => false,
            "dark" or "hc" or "hc-black" or "vs-dark" => true,
            _ => light != true,
        };
        var background = Color(dark ? "#000000" : "#FFFFFF", "editor.background") ?? (dark ? "#1E1E1E" : "#FFFFFF");
        var text = Color(background, "editor.foreground") ?? Opaque(DefaultForeground, background) ?? (dark ? "#D4D4D4" : "#000000");
        var rules = Rules
            .Select(r => r with { Foreground = Opaque(r.Foreground, background) })
            .Where(r => r.Foreground is not null || !string.IsNullOrWhiteSpace(r.FontStyle))
            .ToList();

        // The accent marks the title, selected buttons, matches: a grey one (Monokai's buttons are grey)
        // makes them disappear, so then a bright color of the code is taken instead.
        var accent = new[] { "focusBorder", "button.background", "activityBarBadge.background", "textLink.foreground",
                "progressBar.background", "tab.activeBorder" }
            .Select(key => Color(background, key))
            .Concat(new[] { SyntaxGroup.Function, SyntaxGroup.Keyword, SyntaxGroup.Type, SyntaxGroup.String }
                .Select(g => TokenRules.GroupColor(rules, g)))
            .FirstOrDefault(c => c is not null && IsColorful(c))
            ?? (dark ? "#3794FF" : "#005FB8");

        var file = new ThemeFile
        {
            Name = string.IsNullOrWhiteSpace(Name) ? fallbackName : Name.Trim(),
            Background = background,
            Text = text,
            Accent = accent,
            TokenColors = rules,
            SemanticColors = SemanticColors.Count == 0 ? null : SemanticColors
                .Select(r => r with { Foreground = Opaque(r.Foreground, background) })
                .Where(r => r.Foreground is not null || r.FontStyle is not null).ToList(),
            SemanticHighlighting = SemanticHighlighting,
        };

        foreach (var group in SyntaxGroups.All)
        {
            file.SetSyntax(group, TokenRules.GroupColor(rules, group) ?? text);
        }

        return file;
    }
}
