using System.IO;
using Atoll.Core.Editing;
using Atoll.Core.Languages;

namespace Atoll.Languages.Tests;

/// <summary>Typing rules with the language configurations the packs really ship (taken from VS Code).</summary>
public class RealConfigurationTests
{
    private static LanguageConfiguration Load(string pack, string file) =>
        LanguageConfiguration.Load(Path.Combine(LanguagePackTests.RepoRoot(), "plugins", pack, file));

    private static readonly LanguageConfiguration Ts = Load("lang-typescript", "typescript-language-configuration.json");
    private static readonly LanguageConfiguration Python = Load("lang-python", "language-configuration.json");
    private static readonly LanguageConfiguration Html = Load("lang-html", "language-configuration.json");

    [Fact]
    public void TypeScript_JsDoc()
    {
        Assert.Equal(" */", TypingRules.LongPairClose("  /*", '*', '\0', Ts));

        var split = TypingRules.OnEnter("  /**", " */", "\n", "  ", Ts);
        Assert.Equal("\n   * \n  ", split.Insert);

        // Inside the comment the next line continues it.
        Assert.Equal("\n   * ", TypingRules.OnEnter("   * text", "", "\n", "  ", Ts, previousLine: "  /**").Insert);
    }

    [Fact]
    public void TypeScript_Braces_AndComments()
    {
        Assert.Equal("//", Ts.LineComment);
        Assert.Equal("\n  \n", TypingRules.OnEnter("f() {", "}", "\n", "  ", Ts).Insert);
        Assert.Equal(TypeAction.Default, TypingRules.OnType('\'', ' ', '\0', false, Ts, inComment: true));
        Assert.Equal(TypeAction.InsertPair, TypingRules.OnType('"', ' ', '\0', false, Ts, inComment: true));
    }

    [Fact]
    public void Python_IndentsAfterColon_AndClosesFStrings()
    {
        Assert.Equal("#", Python.LineComment);
        Assert.Equal("\n        ", TypingRules.OnEnter("    def f(x):", "", "\n", "    ", Python).Insert);
        Assert.Equal("\n    ", TypingRules.OnEnter("    x = 1", "", "\n", "    ", Python).Insert);
        Assert.Equal("\"", TypingRules.LongPairClose("print(f", '"', ')', Python));
    }

    [Fact]
    public void Html_Tags_AndComments()
    {
        Assert.Null(Html.LineComment);
        Assert.Equal(("<!--", "-->"), Html.BlockComment);
        Assert.Equal("-->", TypingRules.LongPairClose("<!-", '-', '\0', Html));

        var between = TypingRules.OnEnter("  <div class=\"a\">", "</div>", "\n", "  ", Html);
        Assert.Equal("\n    \n  ", between.Insert);
        Assert.Equal("\n  ", TypingRules.OnEnter("  <br>", "", "\n", "  ", Html).Insert);
    }
}
