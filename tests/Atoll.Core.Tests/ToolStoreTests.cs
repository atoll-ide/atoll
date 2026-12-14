using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Atoll.Core.Languages;
using Atoll.Core.Toolchain;
using Xunit;

namespace Atoll.Core.Tests;

/// <summary>Programs from language plugins: description, the IDE's store, the environment, where a tool comes from.</summary>
public sealed class ToolStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"atoll-tools-{Guid.NewGuid():N}");

    public ToolStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ToolDefinition Php(string version = "8.4.14") => new()
    {
        Id = "php", Name = "PHP", Version = version, Executable = "php.exe", MinVersion = "8.1",
        Downloads = { [ArchiveServer.PlatformKey()!] = new ArchiveDownload { Url = "https://example.test/php.zip", Sha256 = "ab" } },
    };

    /// <summary>Puts the files of an unpacked tool into the store and writes its stamp.</summary>
    private ToolStore Installed(ToolStore store, ToolDefinition definition, params string[] files)
    {
        var folder = store.FolderOf(definition);
        foreach (var file in files.Append(definition.Executable))
        {
            var path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
        }

        store.WriteStamp(definition);
        return store;
    }

    [Fact]
    public void Definition_FromPluginJson()
    {
        const string json = """
            {
              "languages": [ { "id": "php", "extensions": [ ".php" ] } ],
              "tools": [
                {
                  "id": "php", "name": "PHP", "version": "8.4.14", "executable": "php.exe", "minVersion": "8.1",
                  "env": { "PHPRC": "${toolDir}" },
                  "license": "https://www.php.net/license/",
                  "downloads": { "win-x64": { "url": "https://example.test/php.zip", "sha256": "AB", "size": 32000000 } }
                },
                { "id": "../evil", "version": "1", "executable": "x.exe", "downloads": { "win-x64": { "url": "u", "sha256": "s" } } }
              ]
            }
            """;
        var contributions = JsonSerializer.Deserialize<PluginContributions>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var registry = new LanguageRegistry(new[] { new LanguagePack("lang-php", _dir, contributions) });

        var tool = Assert.Single(registry.Tools); // the one with "../" in its id is refused
        Assert.Equal("php@8.4.14", tool.Key);
        Assert.Equal("lang-php", tool.PluginId);
        Assert.Equal("${toolDir}", tool.Env["PHPRC"]);
        Assert.Equal(32000000, tool.Downloads["win-x64"].Size);
        Assert.Equal(new[] { "php.exe" }, tool.ToSpec().Executables);
        Assert.False(contributions.IsEmpty);
    }

    [Fact]
    public void Registry_FirstPluginWins()
    {
        var first = new PluginContributions { Tools = { Php("8.4.14") } };
        var second = new PluginContributions { Tools = { Php("8.3.0") } };
        var registry = new LanguageRegistry(new[] { new LanguagePack("a", _dir, first), new LanguagePack("b", _dir, second) });

        var tool = Assert.Single(registry.Tools);
        Assert.Equal("8.4.14", tool.Version);
        Assert.Equal("a", tool.PluginId);
    }

    [Theory]
    [InlineData("bin/php.exe", true)]
    [InlineData("php.exe", true)]
    [InlineData("../php.exe", false)]
    [InlineData("bin/../../php.exe", false)]
    [InlineData(@"C:\php\php.exe", false)]
    [InlineData("c:php.exe", false)]
    [InlineData("", false)]
    public void Executable_MustStayInside(string executable, bool valid)
    {
        var tool = Php();
        tool.Executable = executable;
        Assert.Equal(valid, tool.IsValid);
    }

    [Fact]
    public void Store_ReadsStamp_PathAndEnv()
    {
        var definition = Php();
        definition.Executable = "bin/php.exe";
        definition.Env["PHPRC"] = "${toolDir}";
        definition.Env["PATH"] = "must not be taken";
        var store = Installed(new ToolStore(_dir), definition);

        var tool = Assert.Single(store.Installed());
        var folder = Path.Combine(_dir, "php@8.4.14");
        Assert.Equal(Path.Combine(folder, "bin", "php.exe"), tool.Executable);
        Assert.Equal(new[] { Path.Combine(folder, "bin") }, tool.PathFolders);
        Assert.Equal(folder, tool.Env["PHPRC"]);
        Assert.False(tool.Env.ContainsKey("PATH"));
        Assert.True(store.IsInstalled(definition));
    }

    [Fact]
    public void Store_Refresh_TakesTheVariablesOfThePluginForTheSameVersion()
    {
        var old = Php();
        old.Env["PHPRC"] = "${toolDir}"; // as lang-php set it before
        var store = Installed(new ToolStore(_dir), old);

        Assert.False(store.Refresh(Php("9.0.0"))); // another version: not this install
        Assert.True(store.Refresh(Php())); // the plugin no longer sets PHPRC
        Assert.Empty(Assert.Single(store.Installed()).Env);
        Assert.False(store.Refresh(Php())); // already in step
    }

    [Fact]
    public void Store_KeepsBeforeRemove()
    {
        var definition = Php();
        definition.BeforeRemove.AddRange(new[] { "build-server", "shutdown" });
        var store = Installed(new ToolStore(_dir), definition);
        Assert.Equal(new[] { "build-server", "shutdown" }, Assert.Single(store.Installed()).BeforeRemove);
    }

    [Fact]
    public void Store_ProgramInRoot_PutsRootOnPath()
    {
        var store = Installed(new ToolStore(_dir), Php());
        Assert.Equal(new[] { Path.Combine(_dir, "php@8.4.14") }, Assert.Single(store.Installed()).PathFolders);
    }

    [Fact]
    public void Store_NewestVersionWins_HalfInstalledSkipped()
    {
        var store = new ToolStore(_dir);
        Installed(store, Php("8.3.9"));
        Installed(store, Php("8.4.14"));
        Installed(store, Php("8.10.0"));
        Directory.CreateDirectory(Path.Combine(_dir, "php@9.0.0")); // unpacked, no stamp: not finished
        File.WriteAllText(Path.Combine(_dir, "php@9.0.0", "php.exe"), "x");

        Assert.Equal("8.10.0", Assert.Single(store.Installed()).Version);
    }

    [Fact]
    public void Store_StampWithoutProgram_DoesNotCount()
    {
        var store = Installed(new ToolStore(_dir), Php());
        File.Delete(Path.Combine(_dir, "php@8.4.14", "php.exe"));
        Assert.Empty(store.Installed());
    }

    [Fact]
    public void Store_StampPointingOutside_IsRefused()
    {
        var folder = Path.Combine(_dir, "evil@1");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(_dir, "outside.exe"), "x");
        File.WriteAllText(Path.Combine(folder, ToolStore.StampFile),
            """{ "id": "evil", "version": "1", "executable": "../outside.exe", "path": [ "." ] }""");
        Assert.Null(ToolStore.Read(folder));

        File.WriteAllText(Path.Combine(folder, "ok.exe"), "x");
        File.WriteAllText(Path.Combine(folder, ToolStore.StampFile),
            """{ "id": "evil", "version": "1", "executable": "ok.exe", "path": [ "../..", "." ] }""");
        Assert.Equal(new[] { folder }, ToolStore.Read(folder)!.PathFolders);
    }

    [Fact]
    public void Store_BrokenStamp_IsSkipped()
    {
        var folder = Path.Combine(_dir, "php@1");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, ToolStore.StampFile), "{ not json");
        Assert.Empty(new ToolStore(_dir).Installed());
        Assert.Empty(new ToolStore(Path.Combine(_dir, "missing")).Installed());
    }

    [Fact]
    public void Store_Remove()
    {
        var store = Installed(new ToolStore(_dir), Php());
        Assert.Null(store.Remove("php", "8.4.14"));
        Assert.Empty(store.Installed());
        Assert.False(Directory.Exists(Path.Combine(_dir, "php@8.4.14")));
        Assert.Null(store.Remove("php", "8.4.14")); // already gone
        Assert.NotNull(store.Remove("..", "1"));
    }

    [Theory]
    [InlineData("8.4.14", "8.4.9", 1)]
    [InlineData("8.10.0", "8.9.9", 1)]
    [InlineData("v22.11.0", "22.11.0", 0)]
    [InlineData("1.2.1", "1.2", 1)]
    [InlineData("3.13.0rc1", "3.13.0", 0)]
    [InlineData("3.12", "3.13.0", -1)]
    [InlineData("", "1.0", -1)]
    public void Versions_Compare(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(VersionComparer.Instance.Compare(a, b)));

    [Fact]
    public void Versions_AtLeast()
    {
        Assert.True(VersionComparer.IsAtLeast("8.4.14", "8.1"));
        Assert.False(VersionComparer.IsAtLeast("7.4.33", "8.1"));
        Assert.True(VersionComparer.IsAtLeast("anything", null));
        Assert.False(VersionComparer.IsAtLeast(null, "1"));
    }

    private static InstalledTool Tool(string id, string folder, Dictionary<string, string>? env = null) =>
        new(id, id, "1", folder, Path.Combine(folder, id + ".exe"), new[] { folder }, env ?? new Dictionary<string, string>());

    [Fact]
    public void Environment_ToolsFirst_NoRepeats()
    {
        var tools = new[] { Tool("php", @"C:\t\php"), Tool("node", @"C:\t\node"), Tool("php2", @"C:\t\php\") };
        var env = ToolEnvironment.Compose(tools, @"C:\Windows;C:\bin", _ => null, Array.Empty<string>());
        Assert.Equal(@"C:\t\php;C:\t\node;C:\Windows;C:\bin", env["PATH"]);

        Assert.Equal(@"C:\Windows", ToolEnvironment.Compose(Array.Empty<InstalledTool>(), @"C:\Windows", _ => null, Array.Empty<string>())["PATH"]);
        Assert.Equal(@"C:\t\php", ToolEnvironment.JoinPath(new[] { @"C:\t\php" }, ""));
    }

    [Fact]
    public void Environment_Variables_SetAndGivenBack()
    {
        var originals = new Dictionary<string, string?> { ["DOTNET_ROOT"] = @"C:\dotnet", ["PHPRC"] = null };
        var dotnet = Tool("dotnet", @"C:\t\dotnet", new() { ["DOTNET_ROOT"] = @"C:\t\dotnet" });
        var other = Tool("dotnet2", @"C:\t\d2", new() { ["DOTNET_ROOT"] = @"C:\t\d2" });

        var set = ToolEnvironment.Compose(new[] { dotnet, other }, "", n => originals.GetValueOrDefault(n), Array.Empty<string>());
        Assert.Equal(@"C:\t\dotnet", set["DOTNET_ROOT"]); // the first tool wins

        // The tool was removed: the variable gets its value from before the IDE touched it.
        var back = ToolEnvironment.Compose(Array.Empty<InstalledTool>(), "", n => originals.GetValueOrDefault(n), new[] { "DOTNET_ROOT", "PHPRC" });
        Assert.Equal(@"C:\dotnet", back["DOTNET_ROOT"]);
        Assert.True(back.ContainsKey("PHPRC"));
        Assert.Null(back["PHPRC"]);
    }

    /// <summary>A machine with only the given programs on PATH, each answering --version.</summary>
    private static ToolchainLookup Machine(Dictionary<string, string> programs) => new()
    {
        FileExists = programs.ContainsKey,
        DirectoryExists = _ => false,
        GetDirectories = _ => Array.Empty<string>(),
        GetEnvironment = name => name switch
        {
            "PATH" => string.Join(';', programs.Keys.Select(Path.GetDirectoryName).Distinct()),
            "PATHEXT" => ".EXE",
            _ => null,
        },
        Run = (file, _, _, _) => Task.FromResult<ProcessOutput?>(programs.TryGetValue(file, out var output) ? new ProcessOutput(0, output) : null),
    };

    [Fact]
    public async Task Resolve_SystemCopy_WhenNewEnough()
    {
        var store = new ToolStore(_dir);
        var status = await ToolResolver.ResolveAsync(Php(), store, Machine(new() { [@"C:\php\php.exe"] = "PHP 8.3.6 (cli)" }));
        Assert.Equal(ToolSource.System, status.Source);
        Assert.Equal(@"C:\php\php.exe", status.Path);
        Assert.Equal("8.3.6", status.Version);
        Assert.True(status.IsUsable);
    }

    [Fact]
    public async Task Resolve_SystemTooOld_IsMissing()
    {
        var status = await ToolResolver.ResolveAsync(Php(), new ToolStore(_dir), Machine(new() { [@"C:\php\php.exe"] = "PHP 7.4.33 (cli)" }));
        Assert.Equal(ToolSource.Missing, status.Source);
        Assert.True(status.SystemTooOld);
        Assert.Equal("7.4.33", status.SystemCopy!.Version);
        Assert.True(status.CanInstall);
    }

    [Fact]
    public async Task Resolve_NothingAnywhere()
    {
        var status = await ToolResolver.ResolveAsync(Php(), new ToolStore(_dir), Machine(new()));
        Assert.Equal(ToolSource.Missing, status.Source);
        Assert.Null(status.SystemCopy);
        Assert.False(status.SystemTooOld);
    }

    [Fact]
    public async Task Resolve_IdeCopyWins_EvenOverSystem()
    {
        var store = Installed(new ToolStore(_dir), Php());
        var status = await ToolResolver.ResolveAsync(Php(), store, Machine(new() { [@"C:\php\php.exe"] = "PHP 8.3.6 (cli)" }));
        Assert.Equal(ToolSource.Ide, status.Source);
        Assert.Equal(Path.Combine(_dir, "php@8.4.14", "php.exe"), status.Path);
        Assert.Equal("8.3.6", status.SystemCopy!.Version);
    }

    [Fact]
    public async Task Resolve_OtherIdeVersion_CountsWhenNewEnough()
    {
        var store = Installed(new ToolStore(_dir), Php("8.3.0"));
        var status = await ToolResolver.ResolveAsync(Php("8.4.14"), store, Machine(new()));
        Assert.Equal(ToolSource.Ide, status.Source);
        Assert.Equal("8.3.0", status.Version);

        var tooOld = Php("8.4.14");
        tooOld.MinVersion = "8.4";
        Assert.Equal(ToolSource.Missing, (await ToolResolver.ResolveAsync(tooOld, store, Machine(new()))).Source);
    }
}
