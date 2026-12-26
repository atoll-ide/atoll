using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Atoll.Core.Files;

namespace Atoll.Core.Editing;

/// <summary>What the project's .editorconfig files say about one file. A null means no rule (or one we do not know).</summary>
/// <param name="IndentSize">Columns of one level; null also for "indent_size = tab" without a tab_width.</param>
public sealed record EditorConfigRules(bool? UseTabs = null, int? IndentSize = null, int? TabWidth = null,
    LineEnding? LineEnding = null, string? Charset = null, bool TrimTrailingWhitespace = false, bool InsertFinalNewline = false)
{
    public static readonly EditorConfigRules None = new();

    public bool HasIndent => UseTabs is not null || IndentSize is not null || TabWidth is not null;

    /// <summary>The file's indentation by the rules; what they leave open comes from the text or the settings.</summary>
    public IndentStyle Apply(IndentStyle detected, IndentStyle fallback)
    {
        var tabs = UseTabs ?? detected.UseTabs;
        var otherwise = tabs == detected.UseTabs ? detected.Size : fallback.Size;
        return new IndentStyle(tabs, tabs ? TabWidth ?? IndentSize ?? otherwise : IndentSize ?? otherwise);
    }

    /// <summary>
    /// How a new (empty) file is to be stored. Not latin1: a letter it does not have would be lost on saving,
    /// and text without such letters is the same bytes in UTF-8.
    /// </summary>
    public TextFileFormat FormatOfEmpty(TextFileFormat otherwise) => Charset switch
    {
        "utf-8" => new(new UTF8Encoding(false), false, otherwise.LineEnding),
        "utf-8-bom" => new(new UTF8Encoding(true), true, otherwise.LineEnding),
        "utf-16le" => new(new UnicodeEncoding(false, true), true, otherwise.LineEnding),
        "utf-16be" => new(new UnicodeEncoding(true, true), true, otherwise.LineEnding),
        _ => otherwise,
    };
}

/// <summary>
/// .editorconfig (editorconfig.org, specification 0.17.2): the project's rules of indentation, line endings
/// and encoding. Only data, so it is read in folders that are not trusted too.
/// </summary>
public sealed class EditorConfig
{
    public const string FileName = ".editorconfig";

    private const long MaxFileSize = 1024 * 1024;

    private readonly List<(EditorConfigGlob Glob, List<(string Key, string Value)> Pairs)> _sections = [];

    private EditorConfig()
    {
    }

    /// <summary>The search for more files stops at this one.</summary>
    public bool IsRoot { get; private set; }

    public static bool IsConfig(string path) => Path.GetFileName(path).Equals(FileName, StringComparison.OrdinalIgnoreCase);

    public static EditorConfig Parse(string text)
    {
        var config = new EditorConfig();
        List<(string, string)>? pairs = null;
        foreach (var raw in text.TrimStart('\uFEFF').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
            {
                continue;
            }

            if (line[0] == '[')
            {
                // A broken header still ends the section before it: its rules are not for those files.
                pairs = [];
                config._sections.Add((EditorConfigGlob.Parse(line.EndsWith(']') ? line[1..^1] : ""), pairs));
                continue;
            }

            var equals = line.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            var key = line[..equals].Trim().ToLowerInvariant();
            var value = line[(equals + 1)..].Trim().ToLowerInvariant(); // all the values we read are case-insensitive
            if (pairs is not null)
            {
                pairs.Add((key, value));
            }
            else if (key == "root")
            {
                config.IsRoot = value == "true";
            }
        }

        return config;
    }

    /// <summary>The rules for a file, from the .editorconfig files of its folder and the ones above. Reads the disk; never throws.</summary>
    public static EditorConfigRules For(string filePath)
    {
        var found = new List<(EditorConfig Config, string RelativePath)>();
        try
        {
            var full = Path.GetFullPath(filePath);
            for (var folder = Path.GetDirectoryName(full); folder is not null; folder = Path.GetDirectoryName(folder))
            {
                if (Read(Path.Combine(folder, FileName)) is not { } config)
                {
                    continue;
                }

                found.Add((config, full[folder.Length..].TrimStart('\\', '/').Replace('\\', '/')));
                if (config.IsRoot)
                {
                    break;
                }
            }
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return EditorConfigRules.None;
        }

        // The closest file last: its rules win.
        return found.Count == 0 ? EditorConfigRules.None : Resolve(found.AsEnumerable().Reverse());
    }

    public static EditorConfigRules Resolve(IEnumerable<(EditorConfig Config, string RelativePath)> files)
    {
        var values = new Dictionary<string, string>();
        foreach (var (config, path) in files)
        {
            foreach (var (glob, pairs) in config._sections)
            {
                if (pairs.Count == 0 || !glob.IsMatch(path))
                {
                    continue;
                }

                foreach (var (key, value) in pairs)
                {
                    values[key] = value;
                }
            }
        }

        var tabWidth = Width("tab_width");
        var size = values.GetValueOrDefault("indent_size") == "tab" ? tabWidth : Width("indent_size");
        return new EditorConfigRules(
            values.GetValueOrDefault("indent_style") switch { "tab" => true, "space" => false, _ => null },
            size,
            tabWidth,
            values.GetValueOrDefault("end_of_line") switch
            {
                "lf" => LineEnding.Lf,
                "crlf" => LineEnding.CrLf,
                "cr" => LineEnding.Cr,
                _ => null,
            },
            values.GetValueOrDefault("charset"),
            values.GetValueOrDefault("trim_trailing_whitespace") == "true",
            values.GetValueOrDefault("insert_final_newline") == "true");

        int? Width(string key) =>
            int.TryParse(values.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 32 ? n : null;
    }

    private static EditorConfig? Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length <= MaxFileSize ? Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // cannot be read: as if it were not there
        }
    }
}
