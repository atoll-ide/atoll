using System;
using System.Collections.Generic;
using System.Linq;

namespace Atoll.Core.Settings;

/// <summary>When files are saved without Ctrl+S.</summary>
public enum AutoSaveMode
{
    /// <summary>Only Ctrl+S (the default: a save may go straight to the server with "upload on save").</summary>
    Off,

    /// <summary>A few seconds after the last edit.</summary>
    AfterDelay,

    /// <summary>When the IDE window loses focus.</summary>
    OnFocusLost,
}

/// <summary>Whether the names of parameters are shown before the arguments of a call.</summary>
public enum ParameterHints
{
    Off,

    /// <summary>Only before values that do not say what they are for: <c>resize(width: 100)</c>.</summary>
    Literals,
    All,
}

/// <summary>How the code editor looks and behaves ("Настройки → Редактор").</summary>
public sealed class EditorSettings
{
    public const double MinFontSize = 6;
    public const double MaxFontSize = 40;
    public const double DefaultFontSize = 13;
    public const string DefaultFontFamily = "Cascadia Code";

    /// <summary>Fonts to fall back to when the chosen one is not installed.</summary>
    public const string FallbackFonts = "Consolas,Courier New";

    public string FontFamily { get; set; } = DefaultFontFamily;

    public double FontSize { get; set; } = DefaultFontSize;

    public bool WordWrap { get; set; }

    /// <summary>Indentation for new files and files whose indentation cannot be detected.</summary>
    public int TabSize { get; set; } = 4;

    public bool InsertSpaces { get; set; } = true;

    /// <summary>Follow the .editorconfig files of projects (<see cref="Editing.EditorConfig"/>).</summary>
    public bool EditorConfig { get; set; } = true;

    public bool ShowWhitespace { get; set; }

    public bool HighlightCurrentLine { get; set; } = true;

    /// <summary>Color names by what the language server says they are, over the colors of the grammar.</summary>
    public bool SemanticColors { get; set; } = true;

    public ParameterHints ParameterHints { get; set; } = ParameterHints.Literals;

    /// <summary>Types the code leaves out, and whatever else the server has to say inside a line.</summary>
    public bool TypeHints { get; set; }

    /// <summary>The small picture of the file to the right of the code.</summary>
    public bool Minimap { get; set; } = true;

    /// <summary>Keep earlier versions of files (<see cref="Files.FileHistory"/>).</summary>
    public bool FileHistory { get; set; } = true;

    /// <summary>For how many days.</summary>
    public int FileHistoryDays { get; set; } = 30;

    public static IReadOnlyList<int> HistoryDays { get; } = new[] { 7, 30, 90 };

    /// <summary>Column of the vertical ruler; 0 — none.</summary>
    public int Ruler { get; set; }

    public AutoSaveMode AutoSave { get; set; } = AutoSaveMode.Off;

    public int AutoSaveDelaySeconds { get; set; } = 2;

    public static IReadOnlyList<int> TabSizes { get; } = new[] { 2, 4, 8 };

    public static IReadOnlyList<int> Rulers { get; } = new[] { 0, 80, 100, 120 };

    /// <summary>The font list for the editor: the chosen font first, then the fallbacks.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string FontFamilyList =>
        string.Join(",", new[] { FontFamily }.Concat(FallbackFonts.Split(','))
            .Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));

    /// <summary>Repairs values from a hand-edited or older settings.json.</summary>
    public void Normalize()
    {
        FontFamily = string.IsNullOrWhiteSpace(FontFamily) ? DefaultFontFamily : FontFamily.Trim();
        FontSize = double.IsFinite(FontSize) ? Math.Clamp(Math.Round(FontSize), MinFontSize, MaxFontSize) : DefaultFontSize;
        TabSize = Math.Clamp(TabSize, 1, 16);
        Ruler = Ruler is < 0 or > 400 ? 0 : Ruler;
        FileHistoryDays = Math.Clamp(FileHistoryDays, 1, 365);
        AutoSaveDelaySeconds = Math.Clamp(AutoSaveDelaySeconds, 1, 600);
        if (!Enum.IsDefined(ParameterHints))
        {
            ParameterHints = ParameterHints.Literals;
        }

        if (!Enum.IsDefined(AutoSave))
        {
            AutoSave = AutoSaveMode.Off;
        }
    }

    /// <summary>Ctrl+wheel and Ctrl+= / Ctrl+-: one point per step, within the limits.</summary>
    public double Zoomed(int steps) => Math.Clamp(Math.Round(FontSize) + steps, MinFontSize, MaxFontSize);

    /// <summary>
    /// Well-known monospaced fonts, offered in the settings when installed (a font list of the whole
    /// system would be hundreds of names, most of them useless for code).
    /// </summary>
    public static IReadOnlyList<string> KnownMonospaceFonts { get; } = new[]
    {
        "Cascadia Code", "Cascadia Mono", "Consolas", "JetBrains Mono", "Fira Code", "Fira Mono", "Source Code Pro",
        "Hack", "Iosevka", "IBM Plex Mono", "Roboto Mono", "Ubuntu Mono", "DejaVu Sans Mono", "Victor Mono",
        "Inconsolata", "Monaspace Neon", "Geist Mono", "Lucida Console", "Courier New",
    };
}
