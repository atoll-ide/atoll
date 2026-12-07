using Atoll.Core.Settings;

namespace Atoll.Core.Tests;

/// <summary>VS Code themes: reading, groups of rules, recoloring a group, import and export.</summary>
public sealed class VsCodeThemeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ide-vstheme-" + Guid.NewGuid().ToString("N"));

    public VsCodeThemeTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    // A small theme written for the tests (not copied from any real theme).
    private const string Theme = """
        {
          // comments and trailing commas are allowed in VS Code themes
          "name": "Test Dark",
          "type": "dark",
          "colors": {
            "editor.background": "#202124",
            "editor.foreground": "#E0E0E0",
            "focusBorder": "#4A90E2",
          },
          "tokenColors": [
            { "settings": { "foreground": "#DDDDDD" } },
            { "scope": "comment", "settings": { "foreground": "#808080", "fontStyle": "italic" } },
            { "scope": ["keyword", "storage.type"], "settings": { "foreground": "#C678DD" } },
            { "scope": "keyword.control", "settings": { "foreground": "#FF79C6" } },
            { "scope": "keyword.operator", "settings": { "foreground": "#56B6C2" } },
            { "scope": "string, string.template", "settings": { "foreground": "#98C379" } },
            { "scope": "variable.other.object.property", "settings": { "foreground": "#E06C7580" } },
            { "scope": "entity.name.tag", "settings": { "foreground": "#E06C75" } },
            { "scope": "entity.other.attribute-name", "settings": { "foreground": "#D19A66" } },
            { "scope": "markup.bold", "settings": { "fontStyle": "bold" } },
          ],
        }
        """;

    [Theory]
    [InlineData("keyword.control.flow.ts", SyntaxGroup.Keyword)]
    [InlineData("storage.type.ts", SyntaxGroup.Keyword)]
    [InlineData("storage.type.primitive.java", SyntaxGroup.Type)]
    [InlineData("support.type.property-name.json", SyntaxGroup.Property)]
    [InlineData("support.type.builtin", SyntaxGroup.Type)]
    [InlineData("variable.other.readwrite", SyntaxGroup.Variable)]
    [InlineData("variable.other.constant", SyntaxGroup.Number)]
    [InlineData("variable.parameter.function", SyntaxGroup.Parameter)]
    [InlineData("meta.tag entity.name.tag.html", SyntaxGroup.Tag)]
    [InlineData("entity.other.attribute-name.class.css", SyntaxGroup.Attribute)]
    [InlineData("punctuation.definition.comment", SyntaxGroup.Comment)]
    [InlineData("string.quoted.double", SyntaxGroup.String)]
    [InlineData("keyword.operator.new.ts", SyntaxGroup.Keyword)]
    public void ScopesFallIntoGroups(string scope, SyntaxGroup group) =>
        Assert.Equal(group, SyntaxGroups.Classify(scope));

    [Theory]
    [InlineData("punctuation.separator")]
    [InlineData("keyword.operator.assignment")]
    [InlineData("markup.heading")]
    [InlineData("keywords")] // not a dotted prefix of "keyword"
    public void PunctuationAndMarkupBelongToNoGroup(string scope) => Assert.Null(SyntaxGroups.Classify(scope));

    [Fact]
    public void ReadsColorsRulesAndSplitsScopes()
    {
        var theme = VsCodeTheme.Load(Write("test-color-theme.json", Theme));

        Assert.Equal("Test Dark", theme.Name);
        Assert.Equal("dark", theme.Type);
        Assert.Equal("#DDDDDD", theme.DefaultForeground);
        Assert.Contains(theme.Rules, r => r.Scope == "storage.type" && r.Foreground == "#C678DD");
        Assert.Contains(theme.Rules, r => r.Scope == "string.template");
        Assert.Contains(theme.Rules, r => r.Scope == "markup.bold" && r.Foreground is null && r.FontStyle == "bold");
        Assert.All(theme.Rules, r => Assert.DoesNotContain(",", r.Scope));
    }

    [Fact]
    public void BecomesOurThemeWithEveryRuleAndGroupColors()
    {
        var file = VsCodeTheme.Load(Write("test-color-theme.json", Theme)).ToThemeFile("fallback");

        Assert.Equal("#202124", file.Background);
        Assert.Equal("#E0E0E0", file.Text);
        Assert.Equal("#4A90E2", file.Accent);
        Assert.Equal("#FF79C6", file.Keyword); // keyword.control is what most keywords are
        Assert.Equal("#98C379", file.String);
        Assert.Equal("#808080", file.Comment);
        Assert.Equal("#E06C75", file.Tag);
        Assert.Equal("#D19A66", file.Attribute);
        Assert.Equal("#E0E0E0", file.Function); // not in the theme: the text color
        Assert.NotNull(file.TokenColors);
        Assert.Equal(11, file.TokenColors!.Count);

        // A translucent color is mixed with the background as VS Code draws it.
        var property = Assert.Single(file.TokenColors, r => r.Scope == "variable.other.object.property");
        Assert.Equal("#80474D", property.Foreground);
    }

    [Fact]
    public void GreyWorkbenchAccentGivesWayToACodeColor()
    {
        var path = Write("grey-color-theme.json", """
            { "type": "dark", "colors": { "editor.background": "#272822", "focusBorder": "#75715E", "button.background": "#75715E" },
              "tokenColors": [ { "scope": "entity.name.function", "settings": { "foreground": "#A6E22E" } } ] }
            """);

        Assert.Equal("#A6E22E", VsCodeTheme.Load(path).ToThemeFile("grey").Accent);
        Assert.False(VsCodeTheme.IsColorful("#75715E"));
        Assert.True(VsCodeTheme.IsColorful("#4A90E2"));
    }

    [Fact]
    public void RecoloringAGroupChangesOnlyItsRules()
    {
        var rules = VsCodeTheme.Load(Write("t.json", Theme)).Rules;

        var changed = TokenRules.Recolor(rules, SyntaxGroup.Keyword, "#123456");

        Assert.Equal("#123456", TokenRules.ColorOf(changed, "keyword.control"));
        Assert.Equal("#123456", TokenRules.ColorOf(changed, "storage.type"));
        Assert.Equal("#98C379", TokenRules.ColorOf(changed, "string"));
        Assert.Equal("#56B6C2", TokenRules.ColorOf(changed, "keyword.operator")); // operators keep their color
        var comment = Assert.Single(changed, r => r.Scope == "comment");
        Assert.Equal("italic", comment.FontStyle); // styles stay
        Assert.Equal(rules.Count, changed.Count);
    }

    [Fact]
    public void RecoloringAGroupTheThemeDoesNotColorAddsRules()
    {
        var rules = VsCodeTheme.Load(Write("t.json", Theme)).Rules;

        var changed = TokenRules.Recolor(rules, SyntaxGroup.Function, "#ABCDEF");

        Assert.Equal("#ABCDEF", TokenRules.ColorOf(changed, "entity.name.function.ts"));
        Assert.True(changed.Count > rules.Count);
    }

    [Fact]
    public void IncludedBaseThemeIsReadFirstAndOverridden()
    {
        Write("base.json", """{ "colors": { "editor.background": "#111111", "editor.foreground": "#EEEEEE" }, "tokenColors": [ { "scope": "string", "settings": { "foreground": "#00FF00" } } ] }""");
        var path = Write("child-color-theme.json", """{ "include": "./base.json", "colors": { "editor.background": "#222222" }, "tokenColors": [ { "scope": "string", "settings": { "foreground": "#FF0000" } } ] }""");

        var file = VsCodeTheme.Load(path).ToThemeFile("child");

        Assert.Equal("child", file.Name);
        Assert.Equal("#222222", file.Background);
        Assert.Equal("#EEEEEE", file.Text);
        Assert.Equal("#FF0000", TokenRules.ColorOf(file.TokenColors!, "string.quoted"));
    }

    [Theory]
    [InlineData("#abc", "#AABBCC")]
    [InlineData("#AABBCC", "#AABBCC")]
    [InlineData("#FFFFFF80", "#808080")]
    [InlineData("red", null)]
    [InlineData("#12345", null)]
    public void ColorsBecomeOpaque(string input, string? expected) =>
        Assert.Equal(expected, VsCodeTheme.Opaque(input, "#000000"));

    [Fact]
    public void TransferTellsTheFormatsApartAndRoundTrips()
    {
        var imported = ThemeTransfer.Read(Write("my-color-theme.json", Theme));
        Assert.NotNull(imported.TokenColors);

        var exported = Path.Combine(_folder, "out.json");
        ThemeTransfer.Write(imported, exported);
        var again = ThemeTransfer.Read(exported);

        Assert.Equal(imported.Name, again.Name);
        Assert.Equal(imported.Keyword, again.Keyword);
        Assert.Equal(imported.TokenColors!.Count, again.TokenColors!.Count);
        Assert.Equal(imported.TokenColors[0], again.TokenColors[0]);
    }

    [Theory]
    [InlineData(@"C:\themes\solarized-dark-color-theme.json", "Solarized dark")]
    [InlineData(@"C:\themes\monokai.json", "Monokai")]
    public void NameFromTheFileName(string path, string name) => Assert.Equal(name, ThemeTransfer.NameFromFile(path));

    [Fact]
    public void NotAThemeIsExplained()
    {
        Assert.Throws<InvalidDataException>(() => ThemeTransfer.Read(Write("a.json", "not json")));
        Assert.Throws<InvalidDataException>(() => ThemeTransfer.Read(Write("b.json", """{ "foo": 1 }""")));
    }
}
