using System;
using System.Collections.Generic;
using Atoll.Core.Languages;
using Atoll.Core.Plugins;
using Xunit;

namespace Atoll.Core.Tests;

public class PluginSuggestionsTests
{
    private static InstalledPlugin Php() => new("lang-php", "PHP", new PluginContributions
    {
        Languages = { new LanguageContribution { Id = "php", Extensions = { ".php", ".PHTML" } } },
    });

    private static InstalledPlugin Docker() => new("lang-docker", "Docker", new PluginContributions
    {
        Languages = { new LanguageContribution { Id = "dockerfile", Filenames = { "Dockerfile" } } },
    });

    private static CatalogEntry Entry(string id, params string[] extensions) =>
        new(id, id.ToUpperInvariant(), "описание", "1.0.0", 2, true, "https://x/" + id + ".zip", new string('a', 64), 1000)
        {
            Extensions = extensions,
        };

    private static PluginSuggestion? Find(string path, InstalledPlugin[]? disabled = null, CatalogEntry[]? catalog = null,
        string[]? installed = null, string[]? dismissed = null) =>
        PluginSuggestions.Find(path, disabled ?? Array.Empty<InstalledPlugin>(), catalog ?? Array.Empty<CatalogEntry>(),
            new HashSet<string>(installed ?? Array.Empty<string>()), new HashSet<string>(dismissed ?? Array.Empty<string>()));

    [Fact]
    public void DisabledInstalledPlugin_IsOfferedFirst_CaseInsensitive()
    {
        var s = Find(@"C:\site\index.phtml", new[] { Php() }, new[] { Entry("lang-php2", ".phtml") });
        Assert.NotNull(s);
        Assert.Equal("lang-php", s!.PluginId);
        Assert.True(s.IsInstalled);
    }

    [Fact]
    public void FileName_MatchesWithoutExtension()
    {
        Assert.Equal("lang-docker", Find(@"C:\app\Dockerfile", new[] { Docker() })!.PluginId);
        Assert.Equal("lang-make", Find(@"C:\app\Makefile", catalog: new[] { Entry("lang-make", "makefile") })!.PluginId);
    }

    [Fact]
    public void Catalog_SkipsInstalledAndDismissed()
    {
        var catalog = new[] { Entry("lang-python", ".py", ".pyw") };
        Assert.Null(Find("a.py", catalog: catalog, installed: new[] { "lang-python" }));
        Assert.Null(Find("a.py", catalog: catalog, dismissed: new[] { "lang-python" }));
        var s = Find("a.pyw", catalog: catalog)!;
        Assert.False(s.IsInstalled);
        Assert.Same(catalog[0], s.Entry);
    }

    [Fact]
    public void DismissedDisabledPlugin_FallsThroughToCatalog() =>
        Assert.Equal("lang-php-alt", Find("x.php", new[] { Php() }, new[] { Entry("lang-php-alt", ".php") }, dismissed: new[] { "lang-php" })!.PluginId);

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("archive.tar.gz")]
    [InlineData(".php")] // a dot-file named like the extension is not a PHP file
    public void NothingMatches(string path) => Assert.Null(Find(path, new[] { Php() }, new[] { Entry("lang-c", ".c") }));

    [Theory]
    [InlineData(@"C:\a\Index.PHP", ".php")]
    [InlineData(@"C:\a\Dockerfile", "dockerfile")]
    public void KeyOf(string path, string key) => Assert.Equal(key, PluginSuggestions.KeyOf(path));

    [Fact]
    public void CatalogIndex_ReadsExtensionsLowerCase()
    {
        var json = """
            { "format": 1, "plugins": [
              { "id": "lang-php", "url": "lang-php.zip", "sha256": "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
                "extensions": [".PHP", ".phtml", 5, ""] },
              { "id": "git", "url": "git.zip", "sha256": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" }
            ] }
            """;
        var list = PluginCatalog.Parse(json, "https://example.org/catalog/index.json");
        Assert.Equal(new[] { ".php", ".phtml" }, list[0].Extensions);
        Assert.Empty(list[1].Extensions);
    }

    [Fact]
    public void ForDebugging_ThePluginWithTheDebuggerIsOffered()
    {
        var js = new InstalledPlugin("lang-typescript", "JS", new PluginContributions
        {
            Debuggers = { new Atoll.Core.Debugging.DebuggerContribution { Type = "pwa-chrome", Command = "node", Languages = { "html" } } },
        });
        var entry = Entry("lang-typescript", ".ts") with { Debugs = ["javascript", "html"] };
        var none = Array.Empty<InstalledPlugin>();

        Assert.True(PluginSuggestions.FindDebugger("html", [Php(), js], [entry], [])!.IsInstalled);
        Assert.Same(entry, PluginSuggestions.FindDebugger("html", none, [Entry("lang-html", ".html"), entry], [])!.Entry);
        Assert.Null(PluginSuggestions.FindDebugger("html", none, [entry], ["lang-typescript"]));
        Assert.Null(PluginSuggestions.FindDebugger("css", [js], [entry], []));
    }
}
