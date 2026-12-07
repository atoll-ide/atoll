using GitPlugin.Core;
using Atoll.Sdk;

namespace GitPlugin.Tests;

public sealed class TreeMarksTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "repo");

    private static string Full(string gitPath) => Path.Combine(Root, gitPath.Replace('/', Path.DirectorySeparatorChar));

    private static GitStatus Status(params GitChange[] changes) => new("main", false, false, null, 0, 0, changes);

    [Fact]
    public void Each_status_gets_its_letter()
    {
        Assert.Equal("M", GitTreeMarks.For(new GitChange("a", null, '.', 'M')).Letter);
        Assert.Equal("U", GitTreeMarks.For(new GitChange("a", null, '?', '?')).Letter);
        Assert.Equal("A", GitTreeMarks.For(new GitChange("a", null, 'A', '.')).Letter);
        Assert.Equal("R", GitTreeMarks.For(new GitChange("b", "a", 'R', '.')).Letter);
        Assert.Equal("D", GitTreeMarks.For(new GitChange("a", null, '.', 'D')).Letter);
        Assert.Equal(FileDecorationKind.Conflict, GitTreeMarks.For(new GitChange("a", null, 'U', 'U')).Kind);
        Assert.Equal("Изменён, часть в индексе", GitTreeMarks.For(new GitChange("a", null, 'M', 'M')).ToolTip);
    }

    [Fact]
    public void Folders_show_the_strongest_mark_inside()
    {
        var marks = GitTreeMarks.Build(Status(
                new GitChange("src/app/new.cs", null, '?', '?'),
                new GitChange("src/app/old.cs", null, '.', 'M'),
                new GitChange("docs/readme.md", null, '?', '?'),
                new GitChange("src/core/x.cs", null, 'U', 'U')),
            [], Full);
        var map = new FileDecorationMap([marks]);

        Assert.Equal(FileDecorationKind.Modified, map.ForFolder(Full("src/app")));
        Assert.Equal(FileDecorationKind.Conflict, map.ForFolder(Full("src")));
        Assert.Equal(FileDecorationKind.Untracked, map.ForFolder(Full("docs")));
        Assert.Null(map.ForFolder(Full("tests")));
        Assert.Equal("U", map.ForFile(Full("src/app/new.cs"))!.Letter);
        Assert.Null(map.ForFile(Full("src/app/same.cs")));
    }

    [Fact]
    public void Everything_under_an_ignored_folder_is_dimmed_and_does_not_mark_parents()
    {
        var ignored = GitTreeMarks.ParseIgnored("bin/\0src/obj/\0build.log\0");
        Assert.Equal(["bin/", "src/obj/", "build.log"], ignored);

        var map = new FileDecorationMap([GitTreeMarks.Build(Status(), ignored, Full)]);
        Assert.Equal(FileDecorationKind.Ignored, map.ForFolder(Full("bin")));
        Assert.Equal(FileDecorationKind.Ignored, map.ForFolder(Full("src/obj/Debug")));
        Assert.Equal(FileDecorationKind.Ignored, map.ForFile(Full("src/obj/Debug/app.dll"))!.Kind);
        Assert.Equal(FileDecorationKind.Ignored, map.ForFile(Full("build.log"))!.Kind);
        Assert.Null(map.ForFolder(Full("src")));
    }

    [Fact]
    public void Stronger_mark_wins_between_providers_and_paths_ignore_case_on_windows()
    {
        var a = new Dictionary<string, FileDecoration> { [Full("x.cs")] = new(FileDecorationKind.Untracked, "U", "") };
        var b = new Dictionary<string, FileDecoration> { [Full("x.cs")] = new(FileDecorationKind.Conflict, "!", "") };
        var map = new FileDecorationMap([a, b]);

        Assert.Equal("!", map.ForFile(Full("x.cs"))!.Letter);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("!", map.ForFile(Full("X.CS"))!.Letter);
        }
    }

    [Fact]
    public void Empty_map_marks_nothing()
    {
        Assert.True(FileDecorationMap.Empty.IsEmpty);
        Assert.Null(FileDecorationMap.Empty.ForFile(Full("a")));
        Assert.Null(FileDecorationMap.Empty.ForFolder(Root));
    }
}
