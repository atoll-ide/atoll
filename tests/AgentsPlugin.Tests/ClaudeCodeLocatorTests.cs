using AgentsPlugin.Setup;

namespace AgentsPlugin.Tests;

public sealed class ClaudeCodeLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-claude-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Touch(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    private string Folder(string name) => Path.Combine(_root, name);

    [Fact]
    public void Exe_on_path_comes_first_then_cmd()
    {
        var cmd = Touch("npmbin", "claude.cmd");
        var exe = Touch("bin", "claude.exe");
        Assert.Equal(exe, ClaudeCodeLocator.Find(Folder("home"), Folder("appdata"), [Folder("npmbin"), Folder("bin")]));
        File.Delete(exe);
        Assert.Equal(cmd, ClaudeCodeLocator.Find(Folder("home"), Folder("appdata"), [Folder("npmbin"), Folder("bin")]));
    }

    [Fact]
    public void Finds_the_installers_folder_even_when_it_is_not_on_path()
    {
        var exe = Touch("home", ".local", "bin", "claude.exe");
        Assert.Equal(exe, ClaudeCodeLocator.Find(Folder("home"), Folder("appdata"), []));
    }

    [Fact]
    public void Finds_npms_global_folder_last()
    {
        var cmd = Touch("appdata", "npm", "claude.cmd");
        Assert.Equal(cmd, ClaudeCodeLocator.Find(Folder("home"), Folder("appdata"), []));
        var exe = Touch("home", ".local", "bin", "claude.exe");
        Assert.Equal(exe, ClaudeCodeLocator.Find(Folder("home"), Folder("appdata"), []));
    }

    [Fact]
    public void Relative_and_broken_path_entries_are_skipped()
    {
        var cwd = Directory.GetCurrentDirectory();
        Directory.CreateDirectory(_root);
        Touch("claude.exe");
        try
        {
            Directory.SetCurrentDirectory(_root); // a project folder with its own "claude.exe"
            Assert.Null(ClaudeCodeLocator.Find(Folder("home"), Folder("appdata"), [".", "bin", "\"\"", "C:\\bad|path"]));
        }
        finally
        {
            Directory.SetCurrentDirectory(cwd);
        }
    }
}
