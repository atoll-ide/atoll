using AgentsPlugin.Chat;

namespace AgentsPlugin.Tests;

public class ChatControllerTests
{
    [Theory]
    [InlineData("a\nb\nc\nd", null, null, "a\nb\nc\nd")]
    [InlineData("a\nb\nc\nd", 2, null, "b\nc\nd")]
    [InlineData("a\nb\nc\nd", 2, 2, "b\nc")]
    [InlineData("a\nb\nc\nd", null, 1, "a")]
    [InlineData("a\nb", 10, 5, "")]
    [InlineData("a\r\nb\r\n", 2, 1, "b\r")]
    public void Lines_from_a_one_based_line_with_a_limit(string text, int? line, int? limit, string expected) =>
        Assert.Equal(expected, ChatController.Lines(text, line, limit));

    [Theory]
    [InlineData("", 0, 0)]
    [InlineData("abc", 0, 3)]
    [InlineData("abc\n", 1, 0)]
    [InlineData("ab\r\ncde", 1, 3)]
    public void The_end_of_a_text_as_line_and_character(string text, int line, int character) =>
        Assert.Equal((line, character), ChatController.EndOf(text));
}

public class ChatLinksTests
{
    [Theory]
    [InlineData("D:/p/a.cs", "D:/p/a.cs", null)]
    [InlineData("D:/p/a.cs#L12", "D:/p/a.cs", 12)]
    [InlineData("D:/p/a.cs#L12-L20", "D:/p/a.cs", 12)]
    [InlineData("D:/p/a.cs#L3C5", "D:/p/a.cs", 3)]
    [InlineData("D:/p/a.cs:7", "D:/p/a.cs", 7)]
    [InlineData("D:/p/a.cs:7:2", "D:/p/a.cs", 7)]
    [InlineData("D:/", "D:/", null)]
    [InlineData("/home/u/a.py:3", "/home/u/a.py", 3)]
    public void A_link_is_a_path_and_maybe_a_line(string link, string path, int? line) =>
        Assert.Equal((path, line), AgentsPlugin.Chat.ChatLinks.Parse(link));
}

public class AgentLimitsTests
{
    [Fact]
    public void The_limits_of_Codex_status_answer()
    {
        const string status = "**Model:** gpt-6.1-terra[medium]  \n**Directory:** D:/p  \n  \n**Token usage:** data not available yet  \n"
            + "**codex 5h limit:** 100% left (resets 19:24)  \n**codex Weekly limit:** 91% left (resets 22:58 on 3 дек.)  \n"
            + "**other 3d limit:** 40% left  \n**codex Credits:** 0";

        var limits = AgentsPlugin.Chat.AgentLimits.ParseStatus(status)!;

        Assert.Equal(
            [("5 hours", 100, "at 19:24"), ("Week", 91, "3 дек. at 22:58"), ("3 days (other)", 40, (string?)null)],
            limits.Windows.Select(w => (w.Label, w.PercentLeft, w.Resets)));
        Assert.Equal("0", limits.Credits);
        Assert.Equal(40, limits.LeastLeft);
    }

    [Fact]
    public void No_limits_yet_is_null() =>
        Assert.Null(AgentsPlugin.Chat.AgentLimits.ParseStatus("**Model:** x  \n**Limits:** data not available yet"));
}

/// <summary>docs/SECURITY.md, S5: the IDE gives the agent only the files of the project.</summary>
public sealed class AgentFileAccessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-fs-" + Guid.NewGuid().ToString("N"));
    private readonly string _project;
    private readonly string _outside;

    public AgentFileAccessTests()
    {
        _project = Path.Combine(_root, "project");
        _outside = Path.Combine(_root, "secret");
        Directory.CreateDirectory(Path.Combine(_project, "src"));
        Directory.CreateDirectory(Path.Combine(_project, ".git", "hooks"));
        Directory.CreateDirectory(_outside);
        File.WriteAllText(Path.Combine(_outside, "id_ed25519"), "key");
    }

    public void Dispose()
    {
        var link = Path.Combine(_project, "src", "elsewhere");
        if (Directory.Exists(link))
        {
            Directory.Delete(link); // the junction itself, not what it points to
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Inside_the_project_yes_outside_and_tricks_no()
    {
        Assert.True(AgentsPlugin.Chat.ChatController.IsInsideFolder(_project, Path.Combine(_project, "src", "a.cs"), write: true));
        Assert.True(AgentsPlugin.Chat.ChatController.IsInsideFolder(_project + "\\", Path.Combine(_project, "new", "b.cs"), write: true));
        Assert.False(AgentsPlugin.Chat.ChatController.IsInsideFolder(_project, Path.Combine(_outside, "id_ed25519"), write: false));
        Assert.False(AgentsPlugin.Chat.ChatController.IsInsideFolder(_project, Path.Combine(_project, "..", "secret", "id_ed25519"), write: false));
        Assert.False(AgentsPlugin.Chat.ChatController.IsInsideFolder(_project, Path.Combine(_project + "-other", "a.txt"), write: false));
        Assert.False(AgentsPlugin.Chat.ChatController.IsInsideFolder(_project, _project, write: false));
        Assert.True(AgentsPlugin.Chat.ChatController.IsInsideFolder(_project, Path.Combine(_project, ".git", "config"), write: false));
        Assert.False(AgentsPlugin.Chat.ChatController.IsInsideFolder(_project, Path.Combine(_project, ".git", "hooks", "pre-commit"), write: true));
    }

    [Fact]
    public void A_link_inside_the_project_that_leads_out_does_not_count()
    {
        // A junction: Windows makes it without administrator rights (a symbolic link needs them).
        var link = Path.Combine(_project, "src", "elsewhere");
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
               {
                   ArgumentList = { "/c", "mklink", "/J", link, _outside },
                   CreateNoWindow = true,
                   RedirectStandardOutput = true,
               })!)
        {
            mklink.WaitForExit();
        }

        Assert.True(Directory.Exists(link), "the junction was not created");
        Assert.True(File.Exists(Path.Combine(link, "id_ed25519")));
        Assert.False(AgentsPlugin.Chat.ChatController.IsInsideFolder(_project, Path.Combine(link, "id_ed25519"), write: false));
    }
}

public class FullAccessModeTests
{
    [Theory]
    [InlineData("agent-full-access", true)]
    [InlineData("full_access", true)]
    [InlineData("agent", false)]
    [InlineData("read-only", false)]
    [InlineData("workspace-write", false)]
    public void Full_access_is_recognized(string mode, bool full) =>
        Assert.Equal(full, AgentsPlugin.Chat.ChatPanel.IsFullAccess(mode));
}
