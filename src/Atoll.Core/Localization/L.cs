using System.Globalization;

namespace Atoll.Core.Localization;

/// <summary>
/// The text of the UI in the language the user chose. Code always gives a stable key and the English text:
/// <c>L.T("plugins.enabled", "Plugin «{0}» enabled", name)</c>. English is the IDE's own language and the
/// fallback; other languages come from language-pack plugins (<c>contributes.localizations</c>) that map keys
/// to translations. A key without a translation shows the English text, so nothing is ever blank.
/// Keys are lowercase words with dots: the area first ("files.", "plugins."), and in a plugin its id ("git.").
/// The English text must be a plain string literal: tools/l10n_extract.py and the tests read it from the code.
/// </summary>
public static class L
{
    private static volatile Catalog _catalog = Catalog.English;

    /// <summary>The language in use, e.g. "en" or "ru".</summary>
    [PluginApi]
    public static string Language => _catalog.Language;

    /// <summary>For numbers and dates in the language in use.</summary>
    [PluginApi]
    public static CultureInfo Culture => _catalog.Culture;

    /// <summary>The translations in use. Set once at startup, before the window is created.</summary>
    public static Catalog Current => _catalog;

    public static void Use(Catalog catalog) => _catalog = catalog;

    /// <summary>A text without placeholders.</summary>
    [PluginApi]
    public static string T(string key, string english) => _catalog.Text(key) ?? english;

    /// <summary>A text with placeholders {0}, {1}… (string.Format); a broken translation falls back to English.</summary>
    [PluginApi]
    public static string T(string key, string english, params object?[] args) => _catalog.Format(key, english, args);

    /// <summary>
    /// A text that depends on a number: <c>L.Plural("files.count", n, "{0} file", "{0} files")</c>. {0} is the
    /// number; further arguments are {1}, {2}… Translations give the forms their language needs (Russian: one,
    /// few, many — «1 файл», «2 файла», «5 файлов»).
    /// </summary>
    [PluginApi]
    public static string Plural(string key, long count, string one, string other, params object?[] args) =>
        _catalog.FormatPlural(key, count, one, other, args);
}
