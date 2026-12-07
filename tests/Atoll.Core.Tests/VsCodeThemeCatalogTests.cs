using Atoll.Core.Settings;

namespace Atoll.Core.Tests;

/// <summary>Finding the themes of an installed VS Code, on a made-up extensions folder.</summary>
public sealed class VsCodeThemeCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ide-vsext-" + Guid.NewGuid().ToString("N"));

    public VsCodeThemeCatalogTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private void Extension(string folder, string package, params (string Path, string Text)[] files)
    {
        var dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "package.json"), package);
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(dir, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
    }

    private const string Theme = """{ "colors": { "editor.background": "#101010" }, "tokenColors": [] }""";

    private static string Package(string publisher, string name, string version, string themes, string displayName = "Nice") => $$"""
        { "publisher": "{{publisher}}", "name": "{{name}}", "version": "{{version}}", "displayName": "{{displayName}}",
          "contributes": { "themes": [ {{themes}} ] } }
        """;

    [Fact]
    public void FindsThemesWithLabelsLightnessAndSource()
    {
        Extension("acme.nice-1.0.0", Package("acme", "nice", "1.0.0",
            """{ "label": "Nice Dark", "uiTheme": "vs-dark", "path": "./themes/dark.json" }, { "label": "Nice Light", "uiTheme": "vs", "path": "./themes/light.json" }"""),
            ("themes/dark.json", Theme), ("themes/light.json", Theme));

        var themes = VsCodeThemeCatalog.Find([(_root, "")]);

        Assert.Equal(["Nice Dark", "Nice Light"], themes.Select(t => t.Label));
        Assert.False(themes[0].IsLight);
        Assert.True(themes[1].IsLight);
        Assert.All(themes, t => Assert.Equal("Nice", t.Source));
    }

    [Fact]
    public void OnlyTheNewestVersionAndNothingRemoved()
    {
        Extension("acme.nice-1.0.0", Package("acme", "nice", "1.0.0", """{ "label": "Old", "path": "./t.json" }"""), ("t.json", Theme));
        Extension("acme.nice-1.10.0", Package("acme", "nice", "1.10.0", """{ "label": "New", "path": "./t.json" }"""), ("t.json", Theme));
        Extension("acme.gone-2.0.0", Package("acme", "gone", "2.0.0", """{ "label": "Gone", "path": "./t.json" }"""), ("t.json", Theme));
        File.WriteAllText(Path.Combine(_root, ".obsolete"), """{ "acme.gone-2.0.0": true }""");

        var labels = VsCodeThemeCatalog.Find([(_root, "")]).Select(t => t.Label).ToList();

        Assert.Equal(["New"], labels);
    }

    [Fact]
    public void LabelsAreTranslatedFromPackageNls()
    {
        Extension("vscode.theme-defaults", Package("vscode", "theme-defaults", "1.0.0",
            """{ "label": "%darkLabel%", "uiTheme": "vs-dark", "path": "./d.json" }""", displayName: "%displayName%"),
            ("d.json", Theme),
            ("package.nls.json", """{ "darkLabel": "Dark Modern", "displayName": { "message": "Default Themes", "comment": ["x"] } }"""));

        var theme = Assert.Single(VsCodeThemeCatalog.Find([(_root, "VS Code")]));

        Assert.Equal("Dark Modern", theme.Label);
        Assert.Equal("VS Code", theme.Source);
    }

    [Fact]
    public void SkipsProprietaryExtensionsTmThemeAndPathsOutside()
    {
        Extension("ms-dotnettools.csharp-2.0.0", Package("ms-dotnettools", "csharp", "2.0.0", """{ "label": "VS 2019", "path": "./t.json" }"""), ("t.json", Theme));
        Extension("acme.old-1.0.0", Package("acme", "old", "1.0.0", """{ "label": "Plist", "path": "./t.tmTheme" }"""), ("t.tmTheme", "<plist/>"));
        Extension("acme.sneaky-1.0.0", Package("acme", "sneaky", "1.0.0", """{ "label": "Outside", "path": "../acme.old-1.0.0/package.json" }"""));

        Assert.Empty(VsCodeThemeCatalog.Find([(_root, "")]));
    }

    [Fact]
    public void ABrokenExtensionDoesNotHideTheOthers()
    {
        Extension("acme.bad-1.0.0", Package("acme", "bad", "1.0.0", """{ "label": "Bad", "path": "./a\u0000b|<>.json" }, { "label": 5, "path": 7 }, "text" """));
        Extension("acme.broken-1.0.0", "{ not json");
        Extension("acme.nice-1.0.0", Package("acme", "nice", "1.0.0", """{ "label": "Good", "path": "./t.json" }"""), ("t.json", Theme));
        // A neighbour whose name starts the same must not count as "inside" another extension.
        Extension("acme.nice-1.0.0x", Package("acme", "other", "1.0.0", """{ "label": "Sibling", "path": "../acme.nice-1.0.0/t.json" }"""));

        Assert.Equal(["Good"], VsCodeThemeCatalog.Find([(_root, "")]).Select(t => t.Label));
    }

    [Fact]
    public void ThemeFileProblemsComeOutAsOneKindOfError()
    {
        var missingBase = Path.Combine(_root, "child.json");
        File.WriteAllText(missingBase, """{ "include": "./nope.json", "tokenColors": [] }""");
        var badBase = Path.Combine(_root, "child2.json");
        File.WriteAllText(badBase, """{ "include": "./a\u0000b.json" }""");

        Assert.Throws<InvalidDataException>(() => VsCodeTheme.Load(missingBase));
        Assert.Throws<InvalidDataException>(() => VsCodeTheme.Load(badBase));
        Assert.Throws<InvalidDataException>(() => VsCodeTheme.Load(Path.Combine(_root, "absent.json")));
    }

    [Fact]
    public void MissingFoldersAreNotAnError() =>
        Assert.Empty(VsCodeThemeCatalog.Find([(Path.Combine(_root, "nope"), "")]));

    [Fact]
    public void FileWithoutTypeFollowsTheExtensionsLightness()
    {
        var path = Path.Combine(_root, "plain.json");
        File.WriteAllText(path, """{ "tokenColors": [ { "scope": "comment", "settings": { "foreground": "#008000" } } ] }""");

        Assert.Equal("#FFFFFF", VsCodeTheme.Load(path).ToThemeFile("p", light: true).Background);
        Assert.Equal("#1E1E1E", VsCodeTheme.Load(path).ToThemeFile("p", light: false).Background);
    }
}
