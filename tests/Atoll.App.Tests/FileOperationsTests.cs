using Atoll.Core.Debugging;

namespace Atoll.App.Tests;

/// <summary>Creating, renaming and deleting files while they are open.</summary>
[Collection(WindowTests.Name)]
public class FileOperationsTests(WindowFixture fixture)
{
    private string Project => Path.GetDirectoryName(fixture.On(w => w.OpenPathsForTests.First(p => p.EndsWith("notes.txt", StringComparison.Ordinal))))!;

    [Fact]
    public async Task A_renamed_folder_takes_its_open_files_along()
    {
        var project = Project;
        var old = Path.Combine(project, "src", "main.py");
        await fixture.OnAsync(w => w.CreateForTestsAsync(old));
        fixture.On(w =>
        {
            w.TypeForTests("one\ntwo\nthree");
            w.BreakpointsForTests.Toggle(old, 2);
            return 0;
        });
        Assert.Equal((old, "one\ntwo\nthree", true, 13), fixture.On(w => w.ActiveForTests));
        var before = fixture.On(w => w.OpenPathsForTests.Count);

        Assert.True(await fixture.OnAsync(w => w.MoveForTestsAsync(Path.Combine(project, "src"), Path.Combine(project, "lib"))));

        var now = Path.Combine(project, "lib", "main.py");
        Assert.Equal((now, "one\ntwo\nthree", true, 13), fixture.On(w => w.ActiveForTests));
        Assert.Equal(before, fixture.On(w => w.OpenPathsForTests.Count));
        Assert.Equal("", File.ReadAllText(now)); // the edits are still not saved
        Assert.Equal(2, Assert.Single(fixture.On(w => w.BreakpointsForTests.For(now))).Line);

        // Only the case of letters
        var upper = Path.Combine(project, "lib", "Main.py");
        Assert.True(await fixture.OnAsync(w => w.MoveForTestsAsync(now, upper)));
        Assert.Equal((upper, "one\ntwo\nthree", true, 13), fixture.On(w => w.ActiveForTests));

        await fixture.OnAsync(w => w.DeleteForTestsAsync(Path.Combine(project, "lib")));
        Assert.DoesNotContain(fixture.On(w => w.OpenPathsForTests), p => p.EndsWith("ain.py", StringComparison.Ordinal));
        Assert.DoesNotContain("lib", fixture.On(w => w.TreeForTests));
        Assert.False(Directory.Exists(Path.Combine(project, "lib")));
    }

    [Fact]
    public async Task A_file_open_in_both_halves_stays_in_both()
    {
        var project = Project;
        var old = Path.Combine(project, "both.txt");
        await fixture.OnAsync(w => w.CreateForTestsAsync(old));
        fixture.On(w => w.RunCommandForTests("editor.splitRight"));
        Assert.Equal(2, fixture.On(w => w.OpenPathsForTests.Count(p => p == old)));

        var now = Path.Combine(project, "halves.txt");
        Assert.True(await fixture.OnAsync(w => w.MoveForTestsAsync(old, now)));

        Assert.Equal(2, fixture.On(w => w.OpenPathsForTests.Count(p => p == now)));
        Assert.DoesNotContain(old, fixture.On(w => w.OpenPathsForTests));
        Assert.Equal(now, fixture.On(w => w.ActiveForTests).Path);
        await fixture.OnAsync(w => w.DeleteForTestsAsync(now));
    }

    [Fact]
    public async Task Save_as_writes_the_new_file_and_leaves_the_first()
    {
        var project = Project;
        var first = Path.Combine(project, "first.txt");
        await fixture.OnAsync(w => w.CreateForTestsAsync(first));
        fixture.On(w =>
        {
            w.TypeForTests("draft");
            return 0;
        });

        var second = Path.Combine(project, "second.txt");
        await fixture.OnAsync(w => w.SaveAsForTestsAsync(second));

        Assert.Equal((second, "draft", false, 5), fixture.On(w => w.ActiveForTests));
        Assert.Equal("draft", File.ReadAllText(second));
        Assert.Equal("", File.ReadAllText(first));
        Assert.DoesNotContain(first, fixture.On(w => w.OpenPathsForTests));
        Assert.Contains("second.txt", fixture.On(w => w.TreeForTests));
        await fixture.OnAsync(w => w.DeleteForTestsAsync(second));
    }
}
