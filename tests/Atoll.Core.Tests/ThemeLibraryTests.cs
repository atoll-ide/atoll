using Atoll.Core.Settings;

namespace Atoll.Core.Tests;

public sealed class ThemeLibraryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ide-themes-" + Guid.NewGuid().ToString("N"));
    private readonly ThemeLibrary _library;

    public ThemeLibraryTests() => _library = new ThemeLibrary(_folder, ["Тёмная", "Светлая"]);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private static ThemeFile Theme(string name, string background = "#202020") =>
        new() { Name = name, Background = background, Text = "#EEEEEE", Accent = "#7B93FF", Radius = 8, Gap = 4, Density = -1, Modified = true };

    [Fact]
    public void Saved_theme_comes_back_with_its_colors_and_not_modified()
    {
        _library.Save(Theme("Роза", "#232136"));

        var theme = Assert.Single(_library.LoadAll());
        Assert.Equal("Роза", theme.Name);
        Assert.Equal("#232136", theme.Background);
        Assert.Equal(8, theme.Radius);
        Assert.Equal(-1, theme.Density);
        Assert.False(theme.Modified);
    }

    [Fact]
    public void Saving_under_the_same_name_replaces_whatever_the_case()
    {
        _library.Save(Theme("Моя", "#111111"));
        _library.Save(Theme("моя", "#222222"));

        var theme = Assert.Single(_library.LoadAll());
        Assert.Equal("#222222", theme.Background);
        Assert.Single(Directory.GetFiles(_folder, "*.json"));
    }

    [Fact]
    public void Delete_removes_only_that_theme()
    {
        _library.Save(Theme("Первая"));
        _library.Save(Theme("Вторая"));

        _library.Delete("первая");
        _library.Delete("нет такой");

        Assert.Equal(["Вторая"], _library.LoadAll().Select(t => t.Name));
    }

    [Fact]
    public void Built_in_and_empty_names_are_refused()
    {
        Assert.True(_library.IsReserved("тёмная"));
        Assert.Throws<ArgumentException>(() => _library.Save(Theme("Тёмная")));
        Assert.Throws<ArgumentException>(() => _library.Save(Theme("  ")));
        Assert.Empty(_library.LoadAll());
    }

    [Fact]
    public void Suggested_name_skips_taken_and_built_in_ones()
    {
        Assert.Equal("Моя тема", _library.SuggestName(""));
        _library.Save(Theme("Моя тема"));
        _library.Save(Theme("Моя тема 2"));

        Assert.Equal("Моя тема 3", _library.SuggestName("Моя тема"));
        Assert.Equal("Светлая 2", _library.SuggestName("Светлая"));
    }

    [Fact]
    public void Names_with_characters_windows_forbids_still_save()
    {
        _library.Save(Theme("A/B: \"тест\"?"));
        _library.Save(Theme("A_B_ _тест__")); // same file name after replacing — must not overwrite the first

        Assert.Equal(2, _library.LoadAll().Count);
        Assert.True(_library.Exists("A/B: \"тест\"?"));
    }

    [Fact]
    public void Broken_and_foreign_files_are_skipped()
    {
        _library.Save(Theme("Хорошая"));
        File.WriteAllText(Path.Combine(_folder, "broken.json"), "{ not json");
        File.WriteAllText(Path.Combine(_folder, "noname.json"), "{ \"Background\": \"#000000\" }");

        Assert.Equal(["Хорошая"], _library.LoadAll().Select(t => t.Name));
    }

    [Fact]
    public void Missing_folder_means_no_themes()
    {
        Assert.Empty(_library.LoadAll());
        Assert.False(_library.Exists("x"));
    }
}
