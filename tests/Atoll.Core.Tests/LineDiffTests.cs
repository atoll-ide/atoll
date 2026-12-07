using Atoll.Core.Editing;

namespace Atoll.Core.Tests;

public class LineDiffTests
{
    private static string Diff(string oldText, string newText) =>
        LineDiff.Unified(LineDiff.Compare(LineDiff.SplitLines(oldText), LineDiff.SplitLines(newText))!, "old", "new");

    [Fact]
    public void Same_texts_give_no_diff() => Assert.Equal("", Diff("a\nb\n", "a\r\nb\r\n"));

    [Fact]
    public void One_changed_line_with_context()
    {
        var oldText = "1\n2\n3\n4\n5\n6\n7\n8\n9\n";
        var newText = "1\n2\n3\n4\nFIVE\n6\n7\n8\n9\n";
        Assert.Equal("--- old\n+++ new\n@@ -2,7 +2,7 @@\n 2\n 3\n 4\n-5\n+FIVE\n 6\n 7\n 8\n", Diff(oldText, newText));
    }

    [Fact]
    public void Insert_and_delete_at_the_edges()
    {
        Assert.Equal("--- old\n+++ new\n@@ -1,1 +1,2 @@\n+new first\n a\n", Diff("a\n", "new first\na\n"));
        Assert.Equal("--- old\n+++ new\n@@ -1,2 +1,1 @@\n a\n-gone\n", Diff("a\ngone\n", "a\n"));
        Assert.Equal("--- old\n+++ new\n@@ -0,0 +1,2 @@\n+x\n+y\n", Diff("", "x\ny\n"));
    }

    [Fact]
    public void Far_apart_changes_make_two_hunks_near_ones_one()
    {
        var lines = Enumerable.Range(1, 30).Select(i => i.ToString()).ToList();
        var changed = lines.ToList();
        changed[2] = "three";
        changed[25] = "twenty-six";
        var diff = Diff(string.Join("\n", lines), string.Join("\n", changed));
        Assert.Equal(2, diff.Split('\n').Count(l => l.StartsWith("@@")));

        changed = lines.ToList();
        changed[2] = "three";
        changed[7] = "eight";
        diff = Diff(string.Join("\n", lines), string.Join("\n", changed));
        Assert.Single(diff.Split('\n'), l => l.StartsWith("@@"));
    }

    [Fact]
    public void Minimal_script_keeps_moved_block_lines_that_match()
    {
        var result = LineDiff.Compare(["a", "b", "c", "a", "b", "b", "a"], ["c", "b", "a", "b", "a", "c"])!;
        Assert.Equal(5, result.Count(l => l.Kind != LineDiff.Kind.Same)); // the classic Myers example: D = 5
        Assert.Equal(["c", "b", "a", "b", "a", "c"], result.Where(l => l.Kind != LineDiff.Kind.Removed).Select(l => l.Text));
        Assert.Equal(["a", "b", "c", "a", "b", "b", "a"], result.Where(l => l.Kind != LineDiff.Kind.Added).Select(l => l.Text));
    }

    [Fact]
    public void Too_different_gives_null()
    {
        var a = Enumerable.Range(0, 300).Select(i => "a" + i).ToList();
        var b = Enumerable.Range(0, 300).Select(i => "b" + i).ToList();
        Assert.Null(LineDiff.Compare(a, b, maxEdits: 100));
        Assert.NotNull(LineDiff.Compare(a, b, maxEdits: 600));
    }

    [Fact]
    public void Big_file_with_few_changes_is_fast()
    {
        var a = Enumerable.Range(0, 200_000).Select(i => "line " + i).ToList();
        var b = a.ToList();
        b[1000] = "changed";
        b.Insert(150_000, "inserted");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = LineDiff.Compare(a, b)!;
        Assert.True(watch.ElapsedMilliseconds < 2000, $"{watch.ElapsedMilliseconds} ms");
        Assert.Equal(3, result.Count(l => l.Kind != LineDiff.Kind.Same));
    }

    [Fact]
    public void Split_lines_ignores_endings_and_final_break()
    {
        Assert.Equal(["a", "b"], LineDiff.SplitLines("a\r\nb\r\n"));
        Assert.Equal(["a", "", "b"], LineDiff.SplitLines("a\n\nb"));
        Assert.Empty(LineDiff.SplitLines(""));
    }
}
