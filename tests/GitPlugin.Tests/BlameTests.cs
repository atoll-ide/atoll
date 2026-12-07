using GitPlugin.Core;

namespace GitPlugin.Tests;

public sealed class BlameTests
{
    private const string Old = "1111111111111111111111111111111111111111";
    private const string New = "2222222222222222222222222222222222222222";
    private const string Zero = "0000000000000000000000000000000000000000";

    // Three lines: 1 and 2 from the old commit (one group), 3 from the new one, 4 not committed.
    private static readonly string Porcelain = string.Join('\n',
        $"{Old} 1 1 2",
        "author Ivan Buttsev",
        "author-mail <ivan@example.com>",
        "author-time 1762905600",
        "author-tz +0300",
        "committer Ivan Buttsev",
        "summary First version",
        "filename a.cs",
        "\tline one",
        $"{Old} 2 2",
        "\tline two",
        $"{New} 3 3 1",
        "author Someone Else",
        "author-mail <else@example.com>",
        "author-time 1763510400",
        "author-tz -0500",
        "summary Fix the thing",
        "previous 1111111111111111111111111111111111111111 a.cs",
        "filename a.cs",
        "\tline three",
        $"{Zero} 4 4 1",
        "author Not Committed Yet",
        "author-mail <not.committed.yet>",
        "author-time 1763600000",
        "author-tz +0000",
        "summary Version of a.cs from a.cs",
        "filename a.cs",
        "\tline four",
        "");

    [Fact]
    public void Each_line_gets_its_commit_with_details_from_the_first_appearance()
    {
        var blame = BlameParser.Parse(Porcelain);

        Assert.Equal([0, 1, 2, 3], blame.Select(b => b.Line));
        Assert.Same(blame[0].Commit, blame[1].Commit);
        Assert.Equal("Ivan Buttsev", blame[1].Commit.Author);
        Assert.Equal("ivan@example.com", blame[0].Commit.AuthorMail);
        Assert.Equal(TimeSpan.FromHours(3), blame[0].Commit.Time.Offset);
        Assert.Equal(TimeSpan.FromHours(-5), blame[2].Commit.Time.Offset);
        Assert.Equal("Fix the thing", blame[2].Commit.Summary);
        Assert.True(blame[3].Commit.IsUncommitted);
        Assert.False(blame[0].Commit.IsUncommitted);
    }

    [Fact]
    public void Consecutive_lines_of_one_commit_make_one_note_with_age()
    {
        var notes = BlameParser.ToAnnotations(BlameParser.Parse(Porcelain));

        Assert.Equal(3, notes.Count);
        Assert.Equal((0, 2), (notes[0].StartLine, notes[0].LineCount));
        Assert.Equal("12.11.2025 Ivan Buttsev", notes[0].Text);
        Assert.Equal(1, notes[0].Age); // the oldest commit of the file
        Assert.Equal(0, notes[1].Age); // the newest
        Assert.Contains("Fix the thing", notes[1].ToolTip);
        Assert.Equal("Не закоммичено", notes[2].Text);
    }

    [Fact]
    public void The_same_commit_again_after_another_one_is_a_new_note()
    {
        var porcelain = string.Join('\n',
            $"{Old} 1 1 1", "author A", "author-time 1", "author-tz +0000", "summary s", "\ta",
            $"{New} 2 2 1", "author B", "author-time 2", "author-tz +0000", "summary t", "\tb",
            $"{Old} 3 3 1", "\tc", "");

        var notes = BlameParser.ToAnnotations(BlameParser.Parse(porcelain));
        Assert.Equal([0, 1, 2], notes.Select(n => n.StartLine));
        Assert.Equal(notes[0].Key, notes[2].Key);
    }

    [Fact]
    public void Empty_output_means_no_lines() => Assert.Empty(BlameParser.Parse(""));
}
