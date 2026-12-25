using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Atoll.Core.Localization;

/// <summary>
/// A UI language a plugin brings: <c>contributes.localizations</c> in plugin.json, shaped like a VS Code
/// language pack. A language-pack plugin translates the IDE and its built-in plugins; any other plugin can
/// bring translations of its own texts the same way.
/// <code>
/// "localizations": [ {
///   "languageId": "ru", "languageName": "Russian", "localizedLanguageName": "Русский",
///   "translations": [ { "id": "atoll", "path": "translations/atoll.json" } ]
/// } ]
/// </code>
/// </summary>
public sealed class LocalizationContribution
{
    /// <summary>A language tag: "ru", "pt-BR".</summary>
    public string LanguageId { get; set; } = "";

    /// <summary>The language's name in English: "Russian".</summary>
    public string LanguageName { get; set; } = "";

    /// <summary>The language's name in itself: "Русский". Shown in the language list.</summary>
    public string LocalizedLanguageName { get; set; } = "";

    /// <summary>Translation files, relative to the plugin's folder.</summary>
    public List<TranslationFile> Translations { get; set; } = new();

    public string DisplayName => LocalizedLanguageName.Length > 0 ? LocalizedLanguageName
        : LanguageName.Length > 0 ? LanguageName : LanguageId;
}

/// <summary>One translation file: <see cref="Id"/> names what it translates ("atoll", "git"), <see cref="Path"/> is where it is.</summary>
public sealed class TranslationFile
{
    public string Id { get; set; } = "";

    public string Path { get; set; } = "";
}

/// <summary>Builds the catalog of a language from the language packs of the enabled plugins.</summary>
public static class LanguagePacks
{
    /// <summary>The IDE's language when the user has not chosen one: Windows' language if a pack for it is installed, else English.</summary>
    public const string Automatic = "auto";

    /// <summary>
    /// The language to use: the chosen one, or for <see cref="Automatic"/> (or nothing chosen) the language of
    /// Windows if one of the packs speaks it; English otherwise.
    /// </summary>
    public static string Resolve(string? chosen, string windowsLanguage, IEnumerable<string> available)
    {
        var list = available.ToList();
        if (!string.IsNullOrWhiteSpace(chosen) && chosen != Automatic)
        {
            return chosen.Equals("en", StringComparison.OrdinalIgnoreCase) || Find(list, chosen) is null ? "en" : Find(list, chosen)!;
        }

        // "ru-RU" finds "ru"; "pt-BR" finds "pt-BR" before "pt".
        return Find(list, windowsLanguage) ?? Find(list, Base(windowsLanguage)) ?? "en";
    }

    /// <summary>
    /// Loads every translation file of <paramref name="language"/> from the given packs, in order (the first
    /// pack that has a key wins). Paths that lead out of a plugin's folder are skipped.
    /// </summary>
    public static Catalog Load(string language, IEnumerable<(string Folder, LocalizationContribution Pack)> packs)
    {
        if (language.Equals("en", StringComparison.OrdinalIgnoreCase))
        {
            return Catalog.English;
        }

        var catalog = new Catalog(language);
        foreach (var (folder, pack) in packs)
        {
            if (!pack.LanguageId.Equals(language, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var root = System.IO.Path.GetFullPath(folder);
            catalog.AddReadmeFolder(System.IO.Path.Combine(root, "readme"));
            foreach (var file in pack.Translations)
            {
                var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, file.Path));
                if (!path.StartsWith(root.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                catalog.AddFile(path);
            }
        }

        return catalog;
    }

    private static string? Find(List<string> available, string language) =>
        available.FirstOrDefault(a => a.Equals(language, StringComparison.OrdinalIgnoreCase));

    private static string Base(string language)
    {
        var dash = language.IndexOfAny(['-', '_']);
        return dash < 0 ? language : language[..dash];
    }
}
