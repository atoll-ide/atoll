using System.Diagnostics;
using Atoll.Core.Debugging;
using Atoll.Core.Files;
using Xunit;

namespace Atoll.Core.Tests;

public sealed class FileOperationsTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "atoll-fileops-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("button.ts", null)]
    [InlineData("components/new/button.ts", null)]
    [InlineData(@"components\button.ts", null)]
    [InlineData(".gitignore", null)]
    [InlineData("console.log", null)]
    [InlineData("taken.txt", NameProblem.Exists)]
    [InlineData("TAKEN.txt", NameProblem.Exists)]
    [InlineData("taken.txt/inside.ts", NameProblem.Exists)]
    [InlineData("", NameProblem.Empty)]
    [InlineData("a//b", NameProblem.Empty)]
    [InlineData("/etc", NameProblem.Empty)]
    [InlineData("../outside.txt", NameProblem.EndsWithDotOrSpace)]
    [InlineData("name.", NameProblem.EndsWithDotOrSpace)]
    [InlineData(@"C:\outside.txt", NameProblem.InvalidCharacter)]
    [InlineData("file.txt:stream", NameProblem.InvalidCharacter)]
    [InlineData("what?", NameProblem.InvalidCharacter)]
    [InlineData("nul", NameProblem.Reserved)]
    [InlineData("Con.txt", NameProblem.Reserved)]
    public void Names_of_new_files(string name, NameProblem? problem)
    {
        File.WriteAllText(Path.Combine(_folder, "taken.txt"), "");
        Assert.Equal(problem, FileOperations.CheckNew(_folder, name));
    }

    [Fact]
    public void A_new_file_gets_its_folders_and_never_replaces_one()
    {
        var path = FileOperations.PathOf(_folder, "a/b/c.txt");
        FileOperations.CreateFile(path);
        Assert.Equal(Path.Combine(_folder, "a", "b", "c.txt"), path);
        Assert.Equal(0, new FileInfo(path).Length);

        File.WriteAllText(path, "text");
        Assert.Throws<IOException>(() => FileOperations.CreateFile(path));
        Assert.Equal("text", File.ReadAllText(path));
    }

    [Fact]
    public void Renaming_does_not_replace_and_can_change_the_case()
    {
        var a = Path.Combine(_folder, "a.txt");
        var b = Path.Combine(_folder, "b.txt");
        File.WriteAllText(a, "a");
        File.WriteAllText(b, "b");
        Assert.Equal(NameProblem.Exists, FileOperations.CheckRename(a, "b.txt"));
        Assert.Equal(NameProblem.InvalidCharacter, FileOperations.CheckRename(a, @"..\c.txt"));
        Assert.Throws<IOException>(() => FileOperations.Move(a, b));
        Assert.Equal("b", File.ReadAllText(b));

        Assert.Null(FileOperations.CheckRename(a, "A.txt"));
        FileOperations.Move(a, Path.Combine(_folder, "A.txt"));
        Assert.Contains(Directory.EnumerateFiles(_folder), f => Path.GetFileName(f) == "A.txt");

        var folder = Directory.CreateDirectory(Path.Combine(_folder, "src")).FullName;
        FileOperations.Move(folder, Path.Combine(_folder, "Src"));
        Assert.Equal("Src", Path.GetFileName(Directory.EnumerateDirectories(_folder).Single()));
    }

    [Theory]
    [InlineData(@"C:\p\src\a.ts", @"C:\p\lib\a.ts")]
    [InlineData(@"C:\p\SRC", @"C:\p\lib")]
    [InlineData(@"C:\p\src2\a.ts", null)]
    [InlineData(@"C:\p", null)]
    public void Paths_follow_a_renamed_folder(string path, string? expected) =>
        Assert.Equal(expected, FileOperations.Follow(path, @"C:\p\src", @"C:\p\lib"));

    [Fact]
    public void A_copy_gets_a_free_name()
    {
        foreach (var name in new[] { "a.txt", "a copy.txt", ".gitignore" })
        {
            File.WriteAllText(Path.Combine(_folder, name), "");
        }

        Assert.Equal("b.txt", Path.GetFileName(FileOperations.FreePath(_folder, "b.txt")));
        Assert.Equal("a copy 2.txt", Path.GetFileName(FileOperations.FreePath(_folder, "a.txt")));
        Assert.Equal(".gitignore copy", Path.GetFileName(FileOperations.FreePath(_folder, ".gitignore")));
    }

    [Fact]
    public void A_folder_is_copied_whole_but_not_into_itself()
    {
        var source = Directory.CreateDirectory(Path.Combine(_folder, "src")).FullName;
        FileOperations.CreateFile(Path.Combine(source, "deep", "a.txt"));
        File.WriteAllText(Path.Combine(source, "deep", "a.txt"), "a");

        Assert.False(FileOperations.FitsInto(source, source));
        Assert.False(FileOperations.FitsInto(source, Path.Combine(source, "deep")));
        Assert.True(FileOperations.FitsInto(source, _folder));
        Assert.Throws<IOException>(() => FileOperations.Copy(source, Path.Combine(source, "deep", "src")));

        Assert.Empty(FileOperations.Copy(source, Path.Combine(_folder, "src copy")));
        Assert.Equal("a", File.ReadAllText(Path.Combine(_folder, "src copy", "deep", "a.txt")));
        Assert.True(File.Exists(Path.Combine(source, "deep", "a.txt")));
    }

    [Fact]
    public void Breakpoints_follow_a_renamed_folder()
    {
        var store = new BreakpointStore();
        store.Set(@"C:\p\src\a.py", new Breakpoint { Line = 3, Condition = "x > 1" });
        store.Toggle(@"C:\p\other.py", 5);
        var changed = new List<string>();
        store.Changed += changed.Add;

        store.Move(@"C:\p\src", @"C:\p\lib");

        Assert.Empty(store.For(@"C:\p\src\a.py"));
        Assert.Equal("x > 1", Assert.Single(store.For(@"C:\p\lib\a.py")).Condition);
        Assert.Single(store.For(@"C:\p\other.py"));
        Assert.Equal(2, changed.Count);
    }

    [Fact]
    public void The_recycle_bin_takes_a_folder_but_not_what_a_link_in_it_points_to()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var kept = Directory.CreateDirectory(Path.Combine(_folder, "kept")).FullName;
        File.WriteAllText(Path.Combine(kept, "mine.txt"), "mine");
        var doomed = Directory.CreateDirectory(Path.Combine(_folder, "doomed")).FullName;
        File.WriteAllText(Path.Combine(doomed, "a.txt"), "a");
        using (var link = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(doomed, "link")}\" \"{kept}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            link.WaitForExit();
        }

        Assert.True(FileOperations.MoveToRecycleBin(doomed, IntPtr.Zero));

        Assert.False(Directory.Exists(doomed));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(kept, "mine.txt")));
    }

    [Fact]
    public void A_file_in_use_is_not_deleted_and_the_error_says_so()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var path = Path.Combine(_folder, "busy.txt");
        using (new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => FileOperations.MoveToRecycleBin(path, IntPtr.Zero));
        }

        Assert.True(File.Exists(path));
    }
}
