using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Atoll.Core.Localization;

/// <summary>
/// The translations of one language, merged from every enabled language pack. A translation file is JSON:
/// <code>
/// {
///   "plugins.enabled": "Плагин «{0}» включён",
///   "files.count": { "one": "{0} файл", "few": "{0} файла", "many": "{0} файлов", "other": "{0} файла" }
/// }
/// </code>
/// Comments and trailing commas are allowed. The first file that gives a key wins.
/// </summary>
public sealed class Catalog
{
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<PluralCategory, string>> _plurals = new(StringComparer.Ordinal);
    private readonly List<string> _errors = new();
    private readonly List<string> _readmeFolders = new();

    public Catalog(string language)
    {
        Language = language;
        Culture = CultureFor(language);
    }

    /// <summary>The IDE's own language: no translations, every text is the English one from the code.</summary>
    public static Catalog English { get; } = new("en");

    public string Language { get; }

    public CultureInfo Culture { get; }

    public int Count => _texts.Count + _plurals.Count;

    /// <summary>Files that could not be read, with the reason; the IDE shows them on the plugins page.</summary>
    public IReadOnlyList<string> Errors => _errors;

    public IEnumerable<string> Keys
    {
        get
        {
            foreach (var key in _texts.Keys)
            {
                yield return key;
            }

            foreach (var key in _plurals.Keys)
            {
                yield return key;
            }
        }
    }

    public string? Text(string key) => _texts.TryGetValue(key, out var text) ? text : null;

    /// <summary>The form of a plural text for this number, or null without a translation.</summary>
    public string? Plural(string key, long count)
    {
        if (_plurals.TryGetValue(key, out var forms))
        {
            var category = PluralRules.Category(Language, count);
            if (forms.TryGetValue(category, out var form) || forms.TryGetValue(PluralCategory.Other, out form))
            {
                return form;
            }
        }

        // A plain text given for a plural key: the same for every number.
        return Text(key);
    }

    /// <summary>The text of a key with its placeholders filled; English if there is no translation or it is broken.</summary>
    public string Format(string key, string english, params object?[] args) => Fill(Text(key), english, args);

    /// <summary>The form of a plural key for <paramref name="count"/>, filled: {0} is the number, the rest follow.</summary>
    public string FormatPlural(string key, long count, string one, string other, params object?[] args)
    {
        var all = new object?[args.Length + 1];
        all[0] = count;
        Array.Copy(args, 0, all, 1, args.Length);
        var english = PluralRules.Category("en", count) == PluralCategory.One ? one : other;
        return Fill(Plural(key, count), english, all);
    }

    private string Fill(string? translated, string english, object?[] args)
    {
        if (translated is not null)
        {
            try
            {
                return string.Format(Culture, translated, args);
            }
            catch (FormatException)
            {
                // A translation with a broken placeholder: the tests catch it, a user still gets readable text.
            }
        }

        try
        {
            return string.Format(Culture, english, args);
        }
        catch (FormatException)
        {
            return english;
        }
    }

    /// <summary>All forms of a plural key (for checks), or null.</summary>
    public IReadOnlyDictionary<PluralCategory, string>? PluralForms(string key) =>
        _plurals.TryGetValue(key, out var forms) ? forms : null;

    /// <summary>A language pack's folder with translated READMEs of plugins, <c>&lt;id&gt;.md</c>; read when a page is opened.</summary>
    public void AddReadmeFolder(string folder) => _readmeFolders.Add(folder);

    /// <summary>The translated README of a plugin, ready to show; null without one.</summary>
    public string? Readme(string pluginId)
    {
        if (!Plugins.PluginPackage.IsValidId(pluginId))
        {
            return null;
        }

        foreach (var folder in _readmeFolders)
        {
            if (Plugins.PluginReadme.ReadFile(Path.Combine(folder, pluginId + ".md")) is { } text)
            {
                return text;
            }
        }

        return null;
    }

    /// <summary>Adds the keys of one translation file; keys already there stay. A bad file is noted in <see cref="Errors"/>.</summary>
    public void AddFile(string path)
    {
        try
        {
            AddJson(File.ReadAllText(path), path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _errors.Add($"{path}: {e.Message}");
        }
    }

    /// <summary>Adds the keys of a translation file's text; <paramref name="source"/> names it in errors.</summary>
    public void AddJson(string json, string source)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, JsonOptions);
        }
        catch (JsonException e)
        {
            _errors.Add($"{source}: {e.Message}");
            return;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                _errors.Add($"{source}: not a JSON object");
                return;
            }

            foreach (var entry in document.RootElement.EnumerateObject())
            {
                if (_texts.ContainsKey(entry.Name) || _plurals.ContainsKey(entry.Name))
                {
                    continue;
                }

                if (entry.Value.ValueKind == JsonValueKind.String)
                {
                    _texts[entry.Name] = entry.Value.GetString()!;
                }
                else if (entry.Value.ValueKind == JsonValueKind.Object)
                {
                    var forms = new Dictionary<PluralCategory, string>();
                    foreach (var form in entry.Value.EnumerateObject())
                    {
                        if (form.Value.ValueKind == JsonValueKind.String && ParseCategory(form.Name) is { } category)
                        {
                            forms[category] = form.Value.GetString()!;
                        }
                    }

                    if (forms.Count > 0)
                    {
                        _plurals[entry.Name] = forms;
                    }
                }
            }
        }
    }

    private static PluralCategory? ParseCategory(string name) => name switch
    {
        "one" => PluralCategory.One,
        "few" => PluralCategory.Few,
        "many" => PluralCategory.Many,
        "other" => PluralCategory.Other,
        _ => null,
    };

    private static CultureInfo CultureFor(string language)
    {
        try
        {
            return CultureInfo.GetCultureInfo(language);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }
}
