using AgentsPlugin.Chat;

namespace AgentsPlugin.Tests;

/// <summary>The IDE's own list of conversations for agents that do not list them.</summary>
public sealed class SessionIndexTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-history-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private SessionIndex Index() => new(Path.Combine(_dir, "history", "agent.json"));

    private static DateTimeOffset At(int day) => new(2026, 12, day, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Conversations_of_a_folder_newest_first_titled_by_their_first_message()
    {
        var index = Index();
        index.Touch("a", @"C:\p", "Why does the build fail?\nHere is the log", At(1));
        index.Touch("b", @"C:\other", "Something else", At(2));
        index.Touch("c", @"C:\p\", "Add a test", At(3));
        index.Touch("a", @"C:\p", "And now?", At(4)); // a later message: moves up, keeps its title

        var list = Index().For(@"c:\P"); // kept on disk; the folder compared as the system does
        Assert.Equal(["a", "c"], list.Select(s => s.SessionId));
        Assert.Equal("Why does the build fail?", list[0].Title);
        Assert.Equal(At(4), list[0].UpdatedAt);
    }

    [Fact]
    public void Removed_conversations_are_gone_and_the_list_has_a_limit()
    {
        var index = Index();
        for (var i = 0; i < SessionIndex.Limit + 5; i++)
        {
            index.Touch($"s{i}", @"C:\p", $"message {i}", At(1).AddMinutes(i));
        }

        Assert.Equal(SessionIndex.Limit, index.For(@"C:\p").Count);
        Assert.DoesNotContain(index.For(@"C:\p"), s => s.SessionId == "s0"); // the oldest went first

        index.Remove($"s{SessionIndex.Limit + 4}");
        Assert.DoesNotContain(index.For(@"C:\p"), s => s.SessionId == $"s{SessionIndex.Limit + 4}");
    }

    [Fact]
    public void Agent_titles_lose_markdown_links_as_codex_makes_them()
    {
        // As Codex 2.12.1 titles a conversation whose first message had a file attached.
        Assert.Equal("Explain how this project is organized@.gitignore",
            AgentsPlugin.Chat.ChatPanel.ReadableTitle("Explain how this project is organized[@.gitignore](file:///D:/IDE/.gitignore)"));
        Assert.Equal("a b", AgentsPlugin.Chat.ChatPanel.ReadableTitle("  a\n\n b "));
        Assert.True(AgentsPlugin.Chat.ChatPanel.ReadableTitle(new string('y', 200)).Length <= 70);
    }

    [Fact]
    public void Titles_are_short_and_an_unreadable_file_is_an_empty_list()
    {
        Assert.Null(SessionIndex.TitleOf("   \n"));
        var title = SessionIndex.TitleOf(new string('x', 200))!;
        Assert.True(title.Length <= 80);
        Assert.EndsWith("…", title);

        Directory.CreateDirectory(Path.Combine(_dir, "history"));
        File.WriteAllText(Path.Combine(_dir, "history", "agent.json"), "{ broken");
        Assert.Empty(Index().For(@"C:\p"));
    }
}
