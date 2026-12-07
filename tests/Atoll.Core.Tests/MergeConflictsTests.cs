using Atoll.Core.Editing;

namespace Atoll.Core.Tests;

public sealed class MergeConflictsTests
{
    private static readonly string[] File =
    [
        "a",                 // 0
        "<<<<<<< HEAD",      // 1
        "mine 1",            // 2
        "mine 2",            // 3
        "=======",           // 4
        "theirs",            // 5
        ">>>>>>> feature/x", // 6
        "b",                 // 7
        "<<<<<<< ours",      // 8
        "m",                 // 9
        "||||||| base",      // 10
        "o",                 // 11
        "=======",           // 12
        "t",                 // 13
        ">>>>>>> theirs",    // 14
    ];

    [Fact]
    public void Finds_both_blocks_with_labels_and_base()
    {
        var conflicts = MergeConflicts.Find(File);

        Assert.Equal(2, conflicts.Count);
        Assert.Equal(new MergeConflict(1, null, 4, 6, "HEAD", "feature/x"), conflicts[0]);
        Assert.Equal((2, 2, 5, 1), (conflicts[0].OursFirst, conflicts[0].OursCount, conflicts[0].TheirsFirst, conflicts[0].TheirsCount));
        Assert.Equal(10, conflicts[1].BaseLine);
        Assert.Equal((9, 1, 1), (conflicts[1].OursFirst, conflicts[1].OursCount, conflicts[1].BaseCount));
    }

    [Fact]
    public void Resolve_keeps_the_chosen_side_without_markers_or_base()
    {
        var conflicts = MergeConflicts.Find(File);
        Assert.Equal(["mine 1", "mine 2"], MergeConflicts.Resolve(File, conflicts[0], ConflictChoice.Ours));
        Assert.Equal(["theirs"], MergeConflicts.Resolve(File, conflicts[0], ConflictChoice.Theirs));
        Assert.Equal(["mine 1", "mine 2", "theirs"], MergeConflicts.Resolve(File, conflicts[0], ConflictChoice.Both));
        Assert.Equal(["m"], MergeConflicts.Resolve(File, conflicts[1], ConflictChoice.Ours));
        Assert.Equal(["m", "t"], MergeConflicts.Resolve(File, conflicts[1], ConflictChoice.Both));
    }

    [Fact]
    public void Broken_or_look_alike_lines_are_not_conflicts()
    {
        Assert.Empty(MergeConflicts.Find(["<<<<<<< HEAD", "x", ">>>>>>> b"])); // no separator
        Assert.Empty(MergeConflicts.Find(["<<<<<<< HEAD", "x", "======="])); // no end
        Assert.Empty(MergeConflicts.Find(["<<<<<<<< eight", "=======", ">>>>>>> b"])); // eight '<'
        Assert.Empty(MergeConflicts.Find(["x <<<<<<< y", "=======", ">>>>>>> b"]));
        Assert.False(MergeConflicts.HasMarkers("a\n=======\nb\n"));
    }

    [Fact]
    public void A_block_restarted_before_its_end_is_taken_from_the_second_start()
    {
        var conflicts = MergeConflicts.Find(["<<<<<<< a", "x", "<<<<<<< b", "y", "=======", "z", ">>>>>>> c"]);
        Assert.Equal(2, Assert.Single(conflicts).StartLine);
    }

    [Fact]
    public void Empty_sides_and_crlf_text()
    {
        var conflicts = MergeConflicts.Find(LineDiff.SplitLines("<<<<<<< HEAD\r\n=======\r\nnew\r\n>>>>>>> b\r\n"));
        var conflict = Assert.Single(conflicts);
        Assert.Equal(0, conflict.OursCount);
        Assert.True(MergeConflicts.HasMarkers("<<<<<<< HEAD\r\n=======\r\n>>>>>>> b\r\n"));
    }
}
