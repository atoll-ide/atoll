using Atoll.Core.Localization;

namespace Atoll.Core.Tests;

/// <summary>
/// UI languages. These tests use Catalog instances only and never switch the global L: tests run in
/// parallel, and other tests read English texts through L.
/// </summary>
public sealed class LocalizationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-l10n-" + Guid.NewGuid().ToString("N"));

    public LocalizationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Theory]
    [InlineData(1, PluralCategory.One)]
    [InlineData(21, PluralCategory.One)]
    [InlineData(101, PluralCategory.One)]
    [InlineData(2, PluralCategory.Few)]
    [InlineData(4, PluralCategory.Few)]
    [InlineData(22, PluralCategory.Few)]
    [InlineData(0, PluralCategory.Many)]
    [InlineData(5, PluralCategory.Many)]
    [InlineData(11, PluralCategory.Many)]
    [InlineData(12, PluralCategory.Many)]
    [InlineData(14, PluralCategory.Many)]
    [InlineData(111, PluralCategory.Many)]
    [InlineData(112, PluralCategory.Many)]
    [InlineData(-3, PluralCategory.Few)]
    public void Russian_has_one_few_and_many(long n, PluralCategory expected) =>
        Assert.Equal(expected, PluralRules.Category("ru", n));

    [Fact]
    public void Other_languages_follow_their_rules()
    {
        Assert.Equal(PluralCategory.One, PluralRules.Category("en", 1));
        Assert.Equal(PluralCategory.Other, PluralRules.Category("en", 0));
        Assert.Equal(PluralCategory.Other, PluralRules.Category("en-GB", 2));
        Assert.Equal(PluralCategory.One, PluralRules.Category("pl", 1));
        Assert.Equal(PluralCategory.Many, PluralRules.Category("pl", 21)); // unlike Russian
        Assert.Equal(PluralCategory.Few, PluralRules.Category("pl", 22));
        Assert.Equal(PluralCategory.Few, PluralRules.Category("cs", 3));
        Assert.Equal(PluralCategory.Other, PluralRules.Category("cs", 5));
        Assert.Equal(PluralCategory.One, PluralRules.Category("fr", 0));
        Assert.Equal(PluralCategory.Other, PluralRules.Category("ja", 1));
        Assert.Equal(PluralCategory.Other, PluralRules.Category("de", 7));
    }

    [Fact]
    public void Texts_and_plurals_come_from_the_translation_with_English_as_fallback()
    {
        var ru = new Catalog("ru");
        ru.AddJson("""
            {
              // comments are fine
              "plugins.enabled": "Плагин «{0}» включён",
              "files.count": { "one": "{0} файл", "few": "{0} файла", "many": "{0} файлов", "other": "{0} файла" },
              "files.in": { "one": "{0} файл в {1}", "other": "{0} файлов в {1}" },
            }
            """, "test");

        Assert.Empty(ru.Errors);
        Assert.Equal("Плагин «Git» включён", ru.Format("plugins.enabled", "Plugin «{0}» enabled", "Git"));
        Assert.Equal("Not translated: 3", ru.Format("other.key", "Not translated: {0}", 3));
        Assert.Equal("1 файл", ru.FormatPlural("files.count", 1, "{0} file", "{0} files"));
        Assert.Equal("3 файла", ru.FormatPlural("files.count", 3, "{0} file", "{0} files"));
        Assert.Equal("11 файлов", ru.FormatPlural("files.count", 11, "{0} file", "{0} files"));
        // A form the translation does not give falls back to "other".
        Assert.Equal("5 файлов в src", ru.FormatPlural("files.in", 5, "{0} file in {1}", "{0} files in {1}", "src"));
        Assert.Equal("1 file", Catalog.English.FormatPlural("files.count", 1, "{0} file", "{0} files"));
        Assert.Equal("2 files", Catalog.English.FormatPlural("files.count", 2, "{0} file", "{0} files"));
    }

    [Fact]
    public void A_broken_translation_shows_the_English_text()
    {
        var ru = new Catalog("ru");
        ru.AddJson("""{ "a": "Сломано {1}", "b": "Скобка {" }""", "test");

        Assert.Equal("Fine x", ru.Format("a", "Fine {0}", "x"));
        Assert.Equal("Brace x", ru.Format("b", "Brace {0}", "x"));
    }

    [Fact]
    public void The_first_file_with_a_key_wins_and_bad_files_are_reported()
    {
        var ru = new Catalog("ru");
        ru.AddJson("""{ "k": "первый" }""", "one");
        ru.AddJson("""{ "k": "второй", "n": "новый" }""", "two");
        ru.AddJson("not json", "three");
        ru.AddJson("[1, 2]", "four");

        Assert.Equal("первый", ru.Text("k"));
        Assert.Equal("новый", ru.Text("n"));
        Assert.Equal(2, ru.Errors.Count);
        Assert.StartsWith("three:", ru.Errors[0]);
        Assert.StartsWith("four:", ru.Errors[1]);
    }

    [Theory]
    [InlineData(null, "ru-RU", "ru")] // automatic: Windows' language when a pack speaks it
    [InlineData("auto", "ru-RU", "ru")]
    [InlineData(null, "de-DE", "en")] // no German pack
    [InlineData("ru", "en-US", "ru")] // chosen
    [InlineData("en", "ru-RU", "en")]
    [InlineData("de", "ru-RU", "en")] // chosen, but its pack is gone
    [InlineData(null, "pt-BR", "pt-BR")]
    public void The_language_is_the_chosen_one_or_Windows_when_a_pack_speaks_it(string? chosen, string windows, string expected) =>
        Assert.Equal(expected, LanguagePacks.Resolve(chosen, windows, ["ru", "pt-BR", "pt"]));

    [Fact]
    public void Packs_of_the_language_are_loaded_in_order_and_cannot_read_outside_their_folder()
    {
        var first = Pack("first", "ru", ("t/a.json", """{ "k": "из первого" }"""));
        var second = Pack("second", "ru", ("t/b.json", """{ "k": "из второго", "only": "только во втором" }"""));
        var german = Pack("german", "de", ("t/c.json", """{ "k": "Deutsch" }"""));
        File.WriteAllText(Path.Combine(_root, "secret.json"), """{ "leak": "секрет" }""");
        var escaping = new LocalizationContribution
        {
            LanguageId = "ru",
            Translations = [new TranslationFile { Id = "x", Path = "../secret.json" }],
        };

        var catalog = LanguagePacks.Load("ru", [first, second, german, (Path.Combine(_root, "escaping"), escaping)]);

        Assert.Equal("ru", catalog.Language);
        Assert.Equal("из первого", catalog.Text("k"));
        Assert.Equal("только во втором", catalog.Text("only"));
        Assert.Null(catalog.Text("leak"));
        Assert.Same(Catalog.English, LanguagePacks.Load("en", [first]));
    }

    [Fact]
    public void Texts_of_a_plugin_json_are_translated_by_keys_built_from_it()
    {
        var contributes = new Atoll.Core.Languages.PluginContributions
        {
            Tools = [new Atoll.Core.Toolchain.ToolDefinition { Id = "php", Name = "PHP", Notice = "Needs the VC++ runtime." }],
            Runners = [new Atoll.Core.Running.RunnerContribution { Language = "c", Name = "C (default compiler)" }],
        };
        var ru = new Catalog("ru");
        ru.AddJson("""{ "plugin.lang-php.tool.php.notice": "Нужна библиотека VC++.", "plugin.lang-php.runner.c.name": "C (компилятор по умолчанию)" }""", "test");

        ManifestTexts.Localize("lang-php", contributes, ru);

        Assert.Equal("PHP", contributes.Tools[0].Name); // no translation: stays English
        Assert.Equal("Нужна библиотека VC++.", contributes.Tools[0].Notice);
        Assert.Equal("C (компилятор по умолчанию)", contributes.Runners[0].Name);
        Assert.Equal("Нет", ManifestTexts.Text(Catalog.English, "plugin.x.name", "Нет")); // English: the manifest's own text
    }

    private (string, LocalizationContribution) Pack(string name, string language, params (string Path, string Json)[] files)
    {
        var folder = Path.Combine(_root, name);
        var pack = new LocalizationContribution { LanguageId = language };
        foreach (var (path, json) in files)
        {
            var full = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, json);
            pack.Translations.Add(new TranslationFile { Id = name, Path = path });
        }

        return (folder, pack);
    }
}
