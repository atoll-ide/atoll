using Atoll.Core.Updates;

namespace Atoll.Core.Tests;

public sealed class UpdateCheckTests
{
    private const string Releases = """
        [
          { "tag_name": "v0.3.0-beta", "html_url": "https://github.com/atoll-ide/atoll/releases/tag/v0.3.0-beta", "draft": true, "prerelease": true },
          { "tag_name": "v0.2.1", "html_url": "https://github.com/atoll-ide/atoll/releases/tag/v0.2.1", "draft": false, "prerelease": true },
          { "tag_name": "v0.2.0", "html_url": "https://github.com/atoll-ide/atoll/releases/tag/v0.2.0", "draft": false, "prerelease": true },
          { "tag_name": "v9.9.9", "html_url": "https://evil.example/download", "draft": false }
        ]
        """;

    [Fact]
    public void The_newest_published_release_above_the_running_version_is_offered()
    {
        var update = UpdateCheck.Newest(Releases, "0.2.0");

        Assert.NotNull(update);
        Assert.Equal("0.2.1", update.Version); // the draft and the link off GitHub do not count
        Assert.Equal("https://github.com/atoll-ide/atoll/releases/tag/v0.2.1", update.PageUrl);
    }

    [Theory]
    [InlineData("0.2.1")]
    [InlineData("0.3.0")]
    public void Nothing_newer_means_no_update(string current) => Assert.Null(UpdateCheck.Newest(Releases, current));

    [Theory]
    [InlineData("not json")]
    [InlineData("{ \"message\": \"API rate limit exceeded\" }")]
    [InlineData("[]")]
    public void Odd_answers_are_no_update(string json) => Assert.Null(UpdateCheck.Newest(json, "0.1.0"));
}
