using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Atoll.Core.Localization;

namespace Atoll.Core.Settings;

/// <summary>A theme as stored on disk: colors as "#RRGGBB", shape in pixels.</summary>
public sealed class ThemeFile
{
    public string Name { get; set; } = "";

    /// <summary>Only in theme.json (the current theme): changed since it was chosen or saved.</summary>
    public bool Modified { get; set; }

    public string? Background { get; set; }
    public string? Text { get; set; }
    public string? Accent { get; set; }
    public string? Keyword { get; set; }
    public string? String { get; set; }
    public string? Comment { get; set; }
    public string? Function { get; set; }
    public string? Type { get; set; }
    public string? Number { get; set; }

    // Added 19.11.2026; null in older files — the group then looks as it always did (see ThemeStore).
    public string? Variable { get; set; }
    public string? Property { get; set; }
    public string? Parameter { get; set; }
    public string? Tag { get; set; }
    public string? Attribute { get; set; }

    /// <summary>
    /// All token rules of an imported VS Code theme (the code looks exactly as there); null for our own
    /// themes, whose rules are built from the group colors.
    /// </summary>
    public List<TokenRule>? TokenColors { get; set; }

    /// <summary>The <c>semanticTokenColors</c> of an imported theme: colors for what a language server says a name is.</summary>
    public List<TokenRule>? SemanticColors { get; set; }

    /// <summary>False: the theme does not want the names colored by the language server.</summary>
    public bool? SemanticHighlighting { get; set; }

    public double Radius { get; set; } = 6;
    public double Gap { get; set; } = 6;

    /// <summary>-1 compact, 0 normal, 1 spacious (<see cref="UiDensity"/>).</summary>
    public int Density { get; set; }

    public ThemeFile Clone()
    {
        var copy = (ThemeFile)MemberwiseClone();
        copy.TokenColors = TokenColors?.ToList();
        copy.SemanticColors = SemanticColors?.ToList();
        return copy;
    }

    public string? GetSyntax(SyntaxGroup group) => group switch
    {
        SyntaxGroup.Keyword => Keyword,
        SyntaxGroup.String => String,
        SyntaxGroup.Comment => Comment,
        SyntaxGroup.Function => Function,
        SyntaxGroup.Type => Type,
        SyntaxGroup.Number => Number,
        SyntaxGroup.Variable => Variable,
        SyntaxGroup.Property => Property,
        SyntaxGroup.Parameter => Parameter,
        SyntaxGroup.Tag => Tag,
        SyntaxGroup.Attribute => Attribute,
        _ => null,
    };

    public void SetSyntax(SyntaxGroup group, string? color)
    {
        switch (group)
        {
            case SyntaxGroup.Keyword: Keyword = color; break;
            case SyntaxGroup.String: String = color; break;
            case SyntaxGroup.Comment: Comment = color; break;
            case SyntaxGroup.Function: Function = color; break;
            case SyntaxGroup.Type: Type = color; break;
            case SyntaxGroup.Number: Number = color; break;
            case SyntaxGroup.Variable: Variable = color; break;
            case SyntaxGroup.Property: Property = color; break;
            case SyntaxGroup.Parameter: Parameter = color; break;
            case SyntaxGroup.Tag: Tag = color; break;
            case SyntaxGroup.Attribute: Attribute = color; break;
        }
    }
}

/// <summary>
/// The user's own themes, one JSON file each in <c>%APPDATA%\Atoll\themes\</c> (a file can be
/// copied to another computer as it is). Names are unique regardless of case; the built-in names are
/// reserved.
/// </summary>
public sealed class ThemeLibrary
{
    private static JsonSerializerOptions JsonOptions => ThemeTransfer.FileOptions;

    private readonly string _folder;
    private readonly IReadOnlyCollection<string> _reserved;

    /// <param name="reserved">Names of built-in themes: a saved theme never takes one of them.</param>
    public ThemeLibrary(string folder, IReadOnlyCollection<string> reserved)
    {
        _folder = folder;
        _reserved = reserved;
    }

    public static string DefaultFolder => Path.Combine(SettingsStore.Folder, "themes");

    /// <summary>All saved themes by name; unreadable files are skipped.</summary>
    public List<ThemeFile> LoadAll()
    {
        var result = new List<ThemeFile>();
        if (!Directory.Exists(_folder))
        {
            return result;
        }

        foreach (var file in Directory.EnumerateFiles(_folder, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<ThemeFile>(File.ReadAllText(file), JsonOptions) is { } theme
                    && theme.Name.Trim().Length > 0)
                {
                    theme.Modified = false;
                    result.Add(theme);
                }
            }
            catch (Exception)
            {
                // A broken file is left alone and not shown.
            }
        }

        return result
            .GroupBy(t => t.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public bool Exists(string name) => LoadAll().Any(t => Same(t.Name, name));

    public bool IsReserved(string name) => _reserved.Any(r => Same(r, name));

    /// <summary>Saves (or replaces) the theme under its name. Throws for an empty or built-in name.</summary>
    public void Save(ThemeFile theme)
    {
        var name = theme.Name.Trim();
        if (name.Length == 0)
        {
            throw new ArgumentException(L.T("themeLibrary.noName", "A theme needs a name."));
        }

        if (IsReserved(name))
        {
            throw new ArgumentException(L.T("themeLibrary.reserved", "“{0}” is a built-in theme; choose another name.", name));
        }

        Directory.CreateDirectory(_folder);
        var copy = theme.Clone();
        copy.Name = name;
        copy.Modified = false;

        // An existing file of this theme keeps its file name (it may differ by case or by an earlier rename).
        var path = FileOf(name) ?? Path.Combine(_folder, FreeFileName(name));
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(copy, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Removes the theme; a missing one is not an error.</summary>
    public void Delete(string name)
    {
        if (FileOf(name) is { } path)
        {
            File.Delete(path);
        }
    }

    /// <summary>"Моя тема", then "Моя тема 2", "Моя тема 3"… — the first name not taken.</summary>
    public string SuggestName(string wanted)
    {
        var taken = LoadAll().Select(t => t.Name).Concat(_reserved).ToList();
        var stem = wanted.Trim().Length > 0 ? wanted.Trim() : L.T("theme.myTheme", "My theme");
        if (!taken.Any(t => Same(t, stem)))
        {
            return stem;
        }

        for (var i = 2; ; i++)
        {
            var candidate = $"{stem} {i}";
            if (!taken.Any(t => Same(t, candidate)))
            {
                return candidate;
            }
        }
    }

    private string? FileOf(string name)
    {
        if (!Directory.Exists(_folder))
        {
            return null;
        }

        foreach (var file in Directory.EnumerateFiles(_folder, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<ThemeFile>(File.ReadAllText(file), JsonOptions) is { } theme && Same(theme.Name, name))
                {
                    return file;
                }
            }
            catch (Exception)
            {
                // not a theme
            }
        }

        return null;
    }

    /// <summary>A file name made of the theme name (characters Windows forbids replaced), not used yet.</summary>
    private string FreeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var stem = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (stem.Length == 0 || stem.Length > 80)
        {
            stem = stem.Length == 0 ? "theme" : stem[..80];
        }

        var candidate = stem + ".json";
        for (var i = 2; File.Exists(Path.Combine(_folder, candidate)); i++)
        {
            candidate = $"{stem} ({i}).json";
        }

        return candidate;
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Theme files to give to someone or to take from them: ours, or a VS Code color theme.</summary>
public static class ThemeTransfer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Reads a theme from a file in either format.</summary>
    /// <exception cref="InvalidDataException">Not a theme (the message says why, in words for the user).</exception>
    public static ThemeFile Read(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException(L.T("themeLibrary.unreadable", "could not read the file: {0}", e.Message));
        }

        bool vsCode;
        try
        {
            using var document = VsCodeTheme.ParseJson(text);
            vsCode = VsCodeTheme.Looks(document.RootElement);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException(L.T("themeLibrary.notJson", "this is not JSON ({0})", e.Message));
        }

        var fallbackName = NameFromFile(path);
        if (vsCode)
        {
            return VsCodeTheme.Load(path).ToThemeFile(fallbackName);
        }

        ThemeFile? theme;
        try
        {
            theme = JsonSerializer.Deserialize<ThemeFile>(text, new JsonSerializerOptions
            {
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException e)
        {
            throw new InvalidDataException(L.T("themeLibrary.notTheme", "the file does not look like a theme ({0})", e.Message));
        }

        if (theme?.Background is null || theme.Text is null)
        {
            throw new InvalidDataException(L.T("themeLibrary.noColors", "the file has no theme colors (neither ours nor VS Code's)"));
        }

        theme.Modified = false;
        if (theme.Name.Trim().Length == 0)
        {
            theme.Name = fallbackName;
        }

        return theme;
    }

    /// <summary>"solarized-dark-color-theme.json" → "Solarized dark".</summary>
    public static string NameFromFile(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path)
            .Replace("-color-theme", "", StringComparison.OrdinalIgnoreCase)
            .Replace('-', ' ')
            .Replace('_', ' ')
            .Trim();
        return name.Length == 0 ? L.T("themeLibrary.defaultName", "Theme") : char.ToUpper(name[0]) + name[1..];
    }

    /// <summary>Writes the theme in our format (the same as a file in the themes folder).</summary>
    public static void Write(ThemeFile theme, string path)
    {
        var copy = theme.Clone();
        copy.Modified = false;
        File.WriteAllText(path, JsonSerializer.Serialize(copy, JsonOptions));
    }

    internal static JsonSerializerOptions FileOptions => JsonOptions;
}
