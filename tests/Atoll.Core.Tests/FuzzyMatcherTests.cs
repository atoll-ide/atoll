using System.Linq;
using Atoll.Core.Search;
using Xunit;

namespace Atoll.Core.Tests;

public class FuzzyMatcherTests
{
    private static readonly string[] Files =
    {
        "src/Atoll.App/MainWindow.axaml",
        "src/Atoll.App/MainWindow.axaml.cs",
        "src/Atoll.App/MainWindow.Files.cs",
        "src/Atoll.App/MainWindow.Theme.cs",
        "src/Atoll.App/UI/ThemePanel.cs",
        "src/Atoll.App/UI/ColorWheel.cs",
        "src/Atoll.Core/Files/TextFile.cs",
        "README.md",
    };

    private static string Best(string query) => Files
        .Select(f => (f, score: FuzzyMatcher.ScorePath(query, f)))
        .Where(x => x.score is not null)
        .OrderByDescending(x => x.score)
        .First().f;

    [Theory]
    [InlineData("mwf", "src/Atoll.App/MainWindow.Files.cs")]
    [InlineData("cw", "src/Atoll.App/UI/ColorWheel.cs")]
    [InlineData("tf", "src/Atoll.Core/Files/TextFile.cs")]
    [InlineData("readme", "README.md")]
    public void BestMatch_IsTheExpectedFile(string query, string expected)
    {
        Assert.Equal(expected, Best(query));
    }

    [Fact]
    public void NoMatch_ReturnsNull()
    {
        Assert.Null(FuzzyMatcher.Score("xyz", "MainWindow.cs"));
    }

    [Fact]
    public void EmptyQuery_MatchesEverything()
    {
        Assert.Equal(0, FuzzyMatcher.Score("", "anything"));
    }

    [Fact]
    public void Matching_IsCaseInsensitive()
    {
        Assert.NotNull(FuzzyMatcher.Score("MAIN", "mainwindow.cs"));
    }

    [Fact]
    public void MatchInFileName_BeatsMatchAcrossFolders()
    {
        var inName = FuzzyMatcher.ScorePath("app", "src/Other/App.cs");
        var acrossFolders = FuzzyMatcher.ScorePath("app", "src/Atoll.App/Readme.md");

        Assert.True(inName > acrossFolders);
    }
}
