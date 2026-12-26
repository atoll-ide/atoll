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

    [Fact]
    public void Notes_and_files_of_the_release_are_read()
    {
        var update = UpdateCheck.Newest("""
            [ { "tag_name": "v0.9.1", "html_url": "https://github.com/atoll-ide/atoll/releases/tag/v0.9.1",
                "body": "Intro\r\n\r\n## New in 0.9.1\r\n\r\n- One\r\n- Two\r\n\r\n## New in 0.9.0\r\n\r\n- Old",
                "assets": [
                  { "name": "Atoll-0.9.1-Setup-x64.exe", "size": 5, "browser_download_url": "https://github.com/atoll-ide/atoll/releases/download/v0.9.1/Atoll-0.9.1-Setup-x64.exe" },
                  { "name": "elsewhere.exe", "size": 5, "browser_download_url": "https://evil.example/elsewhere.exe" },
                  { "name": "odd" }, 7 ] } ]
            """, "0.9.0");

        Assert.NotNull(update);
        Assert.Equal("- One\n- Two", update.Notes);
        Assert.Equal(5, Assert.Single(update.Files).Value.Size);
    }

    [Fact]
    public async Task An_error_of_GitHub_is_not_the_latest_version()
    {
        using var http = new HttpClient(new Refusing());
        await Assert.ThrowsAsync<HttpRequestException>(() => UpdateCheck.FindAsync(http, "0.1.0", CancellationToken.None));
    }

    private sealed class Refusing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden));
    }
}
