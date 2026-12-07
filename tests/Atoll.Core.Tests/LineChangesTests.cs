using Atoll.Core.Editing;

namespace Atoll.Core.Tests;

public sealed class LineChangesTests
{
    [Fact]
    public void Same_text_has_no_changes() => Assert.Empty(LineChanges.Compare("a\nb\n", "a\nb\n")!);

    [Fact]
    public void Added_lines()
    {
        Assert.Equal([new LineChange(1, 2, LineChangeKind.Added)], LineChanges.Compare("a\nd\n", "a\nb\nc\nd\n"));
    }

    [Fact]
    public void Changed_line_is_modified()
    {
        Assert.Equal([new LineChange(1, 1, LineChangeKind.Modified)], LineChanges.Compare("a\nb\nc\n", "a\nB\nc\n"));
    }

    [Fact]
    public void Deleted_lines_mark_the_next_line()
    {
        Assert.Equal([new LineChange(1, 0, LineChangeKind.Deleted)], LineChanges.Compare("a\nb\nc\nd\n", "a\nd\n"));
        Assert.Equal([new LineChange(1, 0, LineChangeKind.Deleted)], LineChanges.Compare("a\nb\n", "a\n"));
    }

    [Fact]
    public void Replacing_one_line_with_three_is_one_modified_and_two_added()
    {
        Assert.Equal(
            [new LineChange(1, 1, LineChangeKind.Modified), new LineChange(2, 2, LineChangeKind.Added)],
            LineChanges.Compare("a\nb\nz\n", "a\nx\ny\nw\nz\n"));
    }

    [Fact]
    public void Several_runs_keep_their_positions()
    {
        var changes = LineChanges.Compare("1\n2\n3\n4\n5\n6\n", "0\n1\n2\nthree\n4\n6\n");
        Assert.Equal(
            [new LineChange(0, 1, LineChangeKind.Added), new LineChange(3, 1, LineChangeKind.Modified), new LineChange(5, 0, LineChangeKind.Deleted)],
            changes);
    }

    [Fact]
    public void Line_endings_do_not_count() => Assert.Empty(LineChanges.Compare("a\r\nb\r\n", "a\nb\n")!);
}
