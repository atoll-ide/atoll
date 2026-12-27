using System.IO.Compression;
using Atoll.Core.Plugins;

namespace Atoll.Core.Tests;

/// <summary>Plugin packages (.zip): checks before unpacking, install, update, removal.</summary>
public sealed class PluginPackageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ide-pkg-" + Guid.NewGuid().ToString("N"));
    private readonly string _plugins;

    public PluginPackageTests()
    {
        Directory.CreateDirectory(_root);
        _plugins = Path.Combine(_root, "plugins");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Zip(params (string Name, string Text)[] entries)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }

        return path;
    }

    private const string Manifest = """{ "id": "lang-demo", "name": "Demo", "version": "1.2.0", "contributes": { "languages": [] } }""";

    /// <summary>docs/SECURITY.md, S8: a plugin without code still names the programs it will have the IDE download and run.</summary>
    [Fact]
    public void A_data_plugin_names_the_programs_it_declares()
    {
        const string manifest = """
            { "id": "lang-demo", "name": "Demo", "version": "1.0.0", "contributes": {
                "languageServers": [
                  { "id": "demo", "name": "Demo LS", "languages": [ "demo" ], "npm": { "packages": [ "demo-ls@1.2.3" ], "binPackage": "demo-ls" } },
                  { "id": "net", "name": "Net LS", "languages": [ "demo" ], "dotnetTool": { "package": "net-ls", "command": "net-ls" } } ],
                "tools": [ { "id": "php", "name": "PHP", "version": "8.4.14" } ] } }
            """;

        var info = PluginPackage.Inspect(Zip(("plugin.json", manifest)), supportedApi: new ApiRange(1, 1));

        Assert.False(info.HasCode);
        Assert.Equal(["language server “Demo LS” (npm: demo-ls@1.2.3)", "language server “Net LS” (NuGet: net-ls)", "program “PHP” 8.4.14"],
            info.DeclaredPrograms);
        Assert.Empty(PluginPackage.Inspect(Zip(("plugin.json", Manifest)), supportedApi: new ApiRange(1, 1)).DeclaredPrograms);
    }

    [Fact]
    public void ReadsTheManifestAtTheRoot()
    {
        var info = PluginPackage.Inspect(Zip(("plugin.json", Manifest), ("syntaxes/demo.json", "{}")), supportedApi: new ApiRange(1, 1));

        Assert.Equal("lang-demo", info.Id);
        Assert.Equal("Demo", info.Name);
        Assert.Equal("1.2.0", info.Version);
        Assert.Equal(1, info.ApiVersion);
        Assert.False(info.HasCode);
        Assert.Equal(2, info.FileCount);
    }

    [Fact]
    public void An_extension_process_counts_as_code_and_needs_API_2()
    {
        const string extension = """{ "id": "todo", "apiVersion": 2, "process": { "command": "bin/todo.exe" } }""";
        var zip = Zip(("plugin.json", extension), ("bin/todo.exe", "MZ"));

        Assert.True(PluginPackage.Inspect(zip, supportedApi: new ApiRange(1, 2)).HasCode);
        var old = Assert.Throws<InvalidDataException>(() => PluginPackage.Inspect(zip, supportedApi: new ApiRange(1, 1)));
        Assert.Contains("needs a newer IDE", old.Message);
    }

    [Fact]
    public void AcceptsAZippedFolderAndInstallsWithoutIt()
    {
        var zip = Zip(("lang-demo/plugin.json", Manifest), ("lang-demo/syntaxes/demo.json", "{}"));

        var result = PluginPackage.Install(zip, _plugins, supportedApi: new ApiRange(1, 1));

        Assert.False(result.NeedsRestart);
        Assert.True(File.Exists(Path.Combine(_plugins, "lang-demo", "plugin.json")));
        Assert.True(File.Exists(Path.Combine(_plugins, "lang-demo", "syntaxes", "demo.json")));
        Assert.Single(Directory.GetDirectories(_plugins)); // no staging folders left
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("syntaxes/../../evil.txt")]
    [InlineData("C:/Windows/evil.txt")]
    [InlineData("/etc/evil")]
    [InlineData("..\\evil.txt")]
    public void RefusesPathsOutsideThePluginFolder(string name)
    {
        var zip = Zip(("plugin.json", Manifest), (name, "x"));

        var error = Assert.Throws<InvalidDataException>(() => PluginPackage.Install(zip, _plugins, new ApiRange(1, 1)));
        Assert.Contains("invalid path", error.Message);
        Assert.False(Directory.Exists(Path.Combine(_plugins, "lang-demo")));
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));
    }

    [Theory]
    [InlineData("""{ "name": "No id" }""", "has no id")]
    [InlineData("""{ "id": "Bad Id!" }""", "does not fit")]
    [InlineData("""{ "id": "x", "apiVersion": 2 }""", "needs a newer IDE")]
    [InlineData("""{ "id": "x", "assembly": "X.dll", "entryType": "X.Entry" }""", "has no X.dll")]
    [InlineData("not json", "not JSON")]
    public void ExplainsWhatIsWrongWithTheManifest(string manifest, string expected)
    {
        var error = Assert.Throws<InvalidDataException>(() => PluginPackage.Inspect(Zip(("plugin.json", manifest)), new ApiRange(1, 1)));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void NotAZipOrNoManifestIsExplained()
    {
        var text = Path.Combine(_root, "a.zip");
        File.WriteAllText(text, "hello");

        Assert.Contains(".zip", Assert.Throws<InvalidDataException>(() => PluginPackage.Inspect(text, new ApiRange(1, 1))).Message);
        Assert.Contains("has no plugin.json", Assert.Throws<InvalidDataException>(() =>
            PluginPackage.Inspect(Zip(("readme.txt", "hi")), new ApiRange(1, 1))).Message);
    }

    [Fact]
    public void UpdateReplacesTheOldVersion()
    {
        PluginPackage.Install(Zip(("plugin.json", Manifest), ("old.txt", "1")), _plugins, new ApiRange(1, 1));

        var result = PluginPackage.Install(Zip(("plugin.json", Manifest.Replace("1.2.0", "1.3.0")), ("new.txt", "2")), _plugins, new ApiRange(1, 1));

        Assert.False(result.NeedsRestart);
        Assert.True(File.Exists(Path.Combine(_plugins, "lang-demo", "new.txt")));
        Assert.False(File.Exists(Path.Combine(_plugins, "lang-demo", "old.txt")));
    }

    [Fact]
    public void BusyOldVersionIsReplacedAtTheNextStart()
    {
        PluginPackage.Install(Zip(("plugin.json", Manifest), ("old.txt", "1")), _plugins, new ApiRange(1, 1));
        var target = Path.Combine(_plugins, "lang-demo");

        InstallResult result;
        using (File.Open(Path.Combine(target, "old.txt"), FileMode.Open, FileAccess.Read, FileShare.None)) // like a loaded .dll
        {
            result = PluginPackage.Install(Zip(("plugin.json", Manifest), ("new.txt", "2")), _plugins, new ApiRange(1, 1));
        }

        Assert.True(result.NeedsRestart);
        Assert.True(File.Exists(Path.Combine(target, "old.txt"))); // untouched until the restart

        PluginPackage.ApplyPending(_plugins);

        Assert.True(File.Exists(Path.Combine(target, "new.txt")));
        Assert.False(File.Exists(Path.Combine(target, "old.txt")));
        Assert.False(Directory.Exists(target + PluginPackage.PendingSuffix));
    }

    [Fact]
    public void UninstallNowOrAtTheNextStart()
    {
        PluginPackage.Install(Zip(("plugin.json", Manifest)), _plugins, new ApiRange(1, 1));
        var target = Path.Combine(_plugins, "lang-demo");

        bool removed;
        using (File.Open(Path.Combine(target, "plugin.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            removed = PluginPackage.Uninstall(target);
        }

        Assert.False(removed);
        Assert.True(PluginPackage.IsMarkedForRemoval(target));

        PluginPackage.ApplyPending(_plugins);
        Assert.False(Directory.Exists(target));

        PluginPackage.Install(Zip(("plugin.json", Manifest)), _plugins, new ApiRange(1, 1));
        Assert.True(PluginPackage.Uninstall(target));
        Assert.False(Directory.Exists(target));
    }
}
