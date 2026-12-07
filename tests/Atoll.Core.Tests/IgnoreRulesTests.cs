using Atoll.Core.Files;

namespace Atoll.Core.Tests;

public class IgnoreRulesTests
{
    private static IgnoreRules Rules(params string[] lines) => new(lines);

    [Theory]
    [InlineData("node_modules/", "node_modules", true, true)]
    [InlineData("node_modules/", "a/node_modules", true, true)]
    [InlineData("node_modules/", "a/node_modules/x/y.js", false, true)]
    [InlineData("node_modules/", "node_modules", false, false)] // a file with that name is not a folder
    [InlineData("*.log", "debug.log", false, true)]
    [InlineData("*.log", "a/b/debug.log", false, true)]
    [InlineData("*.log", "debug.log.txt", false, false)]
    [InlineData("/build", "build", true, true)]
    [InlineData("/build", "src/build", true, false)]
    [InlineData("wp-content/uploads/", "wp-content/uploads/2024/a.jpg", false, true)]
    [InlineData("wp-content/uploads/", "x/wp-content/uploads/a.jpg", false, false)]
    [InlineData("**/cache/", "wp-content/cache/page.html", false, true)]
    [InlineData("**/cache/", "cache/page.html", false, true)]
    [InlineData("a/**/b", "a/b", false, true)]
    [InlineData("a/**/b", "a/x/y/b", false, true)]
    [InlineData("logs/**", "logs/a/b.txt", false, true)]
    [InlineData("file?.txt", "file1.txt", false, true)]
    [InlineData("file?.txt", "file10.txt", false, false)]
    [InlineData("[abc].txt", "b.txt", false, true)]
    [InlineData("[!abc].txt", "b.txt", false, false)]
    [InlineData("Thumbs.db", "images/THUMBS.DB", false, true)]
    [InlineData("a.txt", "a\\b\\a.txt", false, true)]
    public void Matches_like_gitignore(string rule, string path, bool isDirectory, bool ignored) =>
        Assert.Equal(ignored, Rules(rule).IsIgnored(path, isDirectory));

    [Fact]
    public void Negation_includes_again_last_rule_wins()
    {
        var rules = Rules("*.log", "!keep.log");
        Assert.True(rules.IsIgnored("a.log", false));
        Assert.False(rules.IsIgnored("keep.log", false));
        Assert.True(Rules("!keep.log", "*.log").IsIgnored("keep.log", false));
    }

    [Fact]
    public void File_in_excluded_folder_cannot_be_included_again()
    {
        var rules = Rules("cache/", "!cache/keep.txt");
        Assert.True(rules.IsIgnored("cache/keep.txt", false));
    }

    [Fact]
    public void Comments_blank_lines_and_escapes()
    {
        var rules = Rules("# comment", "", "   ", "\\#hash.txt");
        Assert.Equal(["\\#hash.txt"], rules.Patterns);
        Assert.True(rules.IsIgnored("#hash.txt", false));
        Assert.False(rules.IsIgnored("comment", false));
    }

    [Fact]
    public void No_rules_ignore_nothing()
    {
        Assert.False(IgnoreRules.None.IsIgnored("a/b.txt", false));
        Assert.True(IgnoreRules.None.IsEmpty);
    }
}
