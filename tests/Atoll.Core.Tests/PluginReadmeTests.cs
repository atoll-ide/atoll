using Atoll.Core.Localization;
using Atoll.Core.Plugins;

namespace Atoll.Core.Tests;

/// <summary>README.md of a plugin for the plugins page: from its folder, the catalog or a language pack.</summary>
public sealed class PluginReadmeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-readme-" + Guid.NewGuid().ToString("N"));

    public PluginReadmeTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("# Name\n\nText\n\n## More\n", "Text\n\n## More")]
    [InlineData("\uFEFF# Name\r\n\r\nText", "Text")]
    [InlineData("Text # not a title", "Text # not a title")]
    [InlineData("## Section first", "## Section first")]
    [InlineData("# Only a title", null)]
    [InlineData("  \n ", null)]
    [InlineData(null, null)]
    public void The_title_is_left_out(string? markdown, string? expected) => Assert.Equal(expected, PluginReadme.Prepare(markdown));

    [Fact]
    public void A_huge_one_is_cut()
    {
        File.WriteAllText(Path.Combine(_root, "README.md"), new string('a', PluginReadme.MaxLength * 3));

        Assert.Equal(PluginReadme.MaxLength, PluginReadme.Read(_root)!.Length);
        Assert.Equal(PluginReadme.MaxLength, PluginReadme.Prepare(new string('a', PluginReadme.MaxLength * 3))!.Length);
    }

    [Fact]
    public void Without_a_file_there_is_none() => Assert.Null(PluginReadme.Read(Path.Combine(_root, "nothing")));

    [Fact]
    public void A_language_pack_translates_it()
    {
        Directory.CreateDirectory(Path.Combine(_root, "readme"));
        File.WriteAllText(Path.Combine(_root, "readme", "sftp.md"), "# Сервер\n\nТекст");
        File.WriteAllText(Path.Combine(_root, "secret.md"), "secret");
        var pack = new LocalizationContribution { LanguageId = "ru" };

        var catalog = LanguagePacks.Load("ru", [(_root, pack)]);

        Assert.Equal("Текст", catalog.Readme("sftp"));
        Assert.Null(catalog.Readme("git"));
        Assert.Null(catalog.Readme("../secret"));
        Assert.Null(Catalog.English.Readme("sftp"));
    }

    [Fact]
    public void The_catalog_carries_it()
    {
        var sha = new string('a', 64);
        var entries = PluginCatalog.Parse($$"""
            { "plugins": [ { "id": "a", "url": "a.zip", "sha256": "{{sha}}", "readme": "# A\n\nAbout" }, { "id": "b", "url": "b.zip", "sha256": "{{sha}}" } ] }
            """, "https://example.com/index.json");

        Assert.Equal("About", entries[0].Readme);
        Assert.Null(entries[1].Readme);
    }
}
