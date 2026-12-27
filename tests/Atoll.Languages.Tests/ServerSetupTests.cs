using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Atoll.Core.Languages;
using Atoll.Languages.Lsp;

namespace Atoll.Languages.Tests;

/// <summary>The IDE's own Node.js, the shared package store, plugin data folders, .NET tools, settings for servers.</summary>
public sealed class ServerSetupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-setup-{Guid.NewGuid():N}");

    public ServerSetupTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private ServerInstaller Installer() =>
        new(Path.Combine(_dir, "plugins"), Path.Combine(_dir, "packages"), new NodeRuntime(Path.Combine(_dir, "runtime")));

    private static ServerDefinition Extracted(string plugin, string id) => new()
    {
        Id = id, PluginId = plugin, Languages = { id },
        Npm = new NpmServer { Packages = { "vscode-langservers-extracted@4.10.0" }, BinPackage = "vscode-langservers-extracted",
            Bin = $"vscode-{id}-language-server", Args = { "--stdio" } },
    };

    /// <summary>What "npm install" leaves in a folder: the package with its bin script.</summary>
    private static void FakeNpmFiles(string folder, ServerDefinition definition)
    {
        var npm = definition.Npm!;
        var package = Path.Combine(folder, "node_modules", npm.BinPackage);
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, "server.js"), "");
        File.WriteAllText(Path.Combine(package, "package.json"), $$"""{ "bin": { "{{npm.Bin ?? npm.BinPackage}}": "server.js" } }""");
        File.WriteAllText(Path.Combine(folder, "ide-packages.txt"), definition.InstallKey);
    }

    [Fact]
    public void NodeIndex_NewestLtsWithAnArchiveForThePlatform()
    {
        const string index = """
            [ { "version": "v27.1.0", "lts": false, "files": ["win-x64-zip"] },
              { "version": "v26.13.1", "lts": "Lithium", "files": ["linux-x64", "win-x64-7z"] },
              { "version": "v26.13.0", "lts": "Lithium", "files": ["win-x64-zip", "win-arm64-zip"] },
              { "version": "v24.22.3", "lts": "Krypton", "files": ["win-x64-zip"] } ]
            """;

        var release = NodeRuntime.PickLatestLts(index, "win-x64-zip")!;
        Assert.Equal("v26.13.0", release.Version);
        Assert.Equal("node-v26.13.0-win-x64.zip", release.FileName);
        Assert.Equal("https://nodejs.org/dist/v26.13.0/node-v26.13.0-win-x64.zip", release.Url);
        Assert.Equal("node-v26.13.0-win-arm64.zip", NodeRuntime.PickLatestLts(index, "win-arm64-zip")!.FileName);
        Assert.Null(NodeRuntime.PickLatestLts(index, "win-x86-zip"));
    }

    [Fact]
    public void Checksums_FindTheArchiveLine()
    {
        const string sums = "abc123  node-v26.13.0-win-x64.7z\nE612AF99  node-v26.13.0-win-x64.zip\n";

        Assert.Equal("e612af99", NodeRuntime.FindChecksum(sums, "node-v26.13.0-win-x64.zip"));
        Assert.Null(NodeRuntime.FindChecksum(sums, "node-v26.13.0-win-x64.msi"));
    }

    [Fact]
    public void Runtime_UsesTheNewestDownloadedVersion()
    {
        var node = new NodeRuntime(Path.Combine(_dir, "node"));
        Assert.False(node.IsInstalled);

        foreach (var version in new[] { "v24.22.3", "v26.13.1" })
        {
            var folder = Path.Combine(_dir, "node", version);
            Directory.CreateDirectory(Path.Combine(folder, "node_modules", "npm", "bin"));
            File.WriteAllText(Path.Combine(folder, "node.exe"), "");
            File.WriteAllText(Path.Combine(folder, "node_modules", "npm", "bin", "npm-cli.js"), "");
        }

        Assert.True(node.IsInstalled);
        Assert.Contains("v26.13.1", node.NodePath);
    }

    [Fact]
    public void StoreKey_IsASafeFolderName()
    {
        Assert.Equal("typescript-language-server+typescript@6", ServerInstaller.StoreKey("typescript-language-server typescript@6"));
        Assert.Equal("@scope+pkg@1.0", ServerInstaller.StoreKey("@scope/pkg@1.0"));
    }

    [Fact]
    public void SamePackages_AreStoredOnce_ForSeveralPlugins()
    {
        var installer = Installer();
        var html = Extracted("lang-html", "html");
        var css = Extracted("lang-css", "css");

        Assert.Equal(installer.FolderOf(html), installer.FolderOf(css));
        Assert.Equal(Path.Combine(_dir, "packages", "npm", "vscode-langservers-extracted@4.10.0"), installer.FolderOf(html));
        Assert.NotEqual(installer.DataFolderOf(html), installer.DataFolderOf(css));

        // HTML had it installed before (a full copy in its plugin folder): it moves into the store.
        FakeNpmFiles(installer.DataFolderOf(html), html);
        installer.AdoptOldCopies(html, Path.Combine(_dir, "servers"));
        Assert.True(installer.IsInstalled(html));
        Assert.False(Directory.Exists(Path.Combine(installer.DataFolderOf(html), "node_modules")));

        // CSS needs the same packages: already in the store, only a reference is missing.
        Assert.True(installer.IsInStore(css));
        Assert.False(installer.IsInstalled(css));
    }

    [Fact]
    public void OldCopy_WhenTheStoreHasIt_IsDeleted_DataStays()
    {
        var installer = Installer();
        var html = Extracted("lang-html", "html");
        var json = Extracted("lang-json", "json");
        FakeNpmFiles(installer.DataFolderOf(html), html);
        installer.AdoptOldCopies(html, Path.Combine(_dir, "servers"));

        var jsonData = installer.DataFolderOf(json);
        FakeNpmFiles(jsonData, json);
        Directory.CreateDirectory(Path.Combine(jsonData, "logs"));
        installer.AdoptOldCopies(json, Path.Combine(_dir, "servers"));

        Assert.True(installer.IsInstalled(json));
        Assert.False(Directory.Exists(Path.Combine(jsonData, "node_modules")));
        Assert.True(Directory.Exists(Path.Combine(jsonData, "logs")));
        Assert.Equal(new[] { "lang-html" }, installer.OtherUsersOf(json));
    }

    [Fact]
    public void Uninstall_KeepsSharedFiles_UntilTheLastPluginGoes()
    {
        var installer = Installer();
        var html = Extracted("lang-html", "html");
        var css = Extracted("lang-css", "css");
        FakeNpmFiles(installer.DataFolderOf(html), html);
        installer.AdoptOldCopies(html, Path.Combine(_dir, "servers"));
        FakeNpmFiles(installer.DataFolderOf(css), css);
        installer.AdoptOldCopies(css, Path.Combine(_dir, "servers"));
        var store = installer.FolderOf(html);

        Assert.Null(installer.Uninstall(html));
        Assert.False(installer.IsInstalled(html));
        Assert.True(installer.IsInstalled(css));
        Assert.True(Directory.Exists(store));
        Assert.False(Directory.Exists(installer.DataFolderOf(html)));

        Assert.Null(installer.Uninstall(css));
        Assert.False(Directory.Exists(store));
    }

    [Fact]
    public void LegacyInstall_MovesIntoTheStore_LeftoversIntoThePluginData()
    {
        var installer = Installer();
        var definition = new ServerDefinition
        {
            Id = "typescript", PluginId = "lang-typescript", Languages = { "typescript" },
            Npm = new NpmServer { Packages = { "typescript-language-server", "typescript@6" }, BinPackage = "typescript-language-server" },
        };
        var legacy = Path.Combine(_dir, "servers");
        FakeNpmFiles(Path.Combine(legacy, "typescript"), definition);
        Directory.CreateDirectory(Path.Combine(legacy, "typescript", "cache"));

        installer.AdoptOldCopies(definition, legacy);

        Assert.True(installer.IsInstalled(definition));
        Assert.True(Directory.Exists(Path.Combine(installer.DataFolderOf(definition), "cache")));
        Assert.False(Directory.Exists(legacy));
    }

    [Fact]
    public async Task OtherPackages_MakeTheServerOutdated_AndTheOldSetIsLetGo()
    {
        var installer = Installer();
        var old = Extracted("lang-html", "html");
        FakeNpmFiles(installer.DataFolderOf(old), old);
        installer.AdoptOldCopies(old, Path.Combine(_dir, "servers"));
        var oldStore = installer.FolderOf(old);

        var newer = Extracted("lang-html", "html");
        newer.Npm!.Packages[0] = "vscode-langservers-extracted@4.11.0";
        Assert.True(installer.IsOutdated(newer));
        Assert.False(installer.IsInstalled(newer));

        // The new set is in the store (as "npm install" leaves it there): installing only moves the plugin's reference.
        FakeNpmFiles(installer.FolderOf(newer), newer);
        Assert.Null(await installer.InstallAsync(newer, CancellationToken.None));
        Assert.True(installer.IsInstalled(newer));
        Assert.False(Directory.Exists(oldStore)); // nobody uses 4.10.0 any more
    }

    [Fact]
    public void Launch_UsesOwnNode_AndTheStoreFiles()
    {
        var installer = Installer();
        var definition = new ServerDefinition
        {
            Id = "python", PluginId = "lang-python", Languages = { "python" },
            Npm = new NpmServer { Packages = { "basedpyright@1.40.2" }, BinPackage = "basedpyright", Bin = "basedpyright-langserver",
                Args = { "--stdio", "--log=${pluginDir}" } },
        };
        Assert.Equal("the IDE's Node.js is missing", installer.FindLaunch(definition).Problem);

        var nodeFolder = Path.Combine(_dir, "runtime", "v26.13.1");
        Directory.CreateDirectory(nodeFolder);
        File.WriteAllText(Path.Combine(nodeFolder, "node.exe"), "");
        FakeNpmFiles(installer.FolderOf(definition), definition);

        var launch = installer.FindLaunch(definition).Launch!;
        Assert.Equal(Path.Combine(nodeFolder, "node.exe"), launch.FileName);
        Assert.Equal(new[]
        {
            Path.Combine(installer.FolderOf(definition), "node_modules", "basedpyright", "server.js"), "--stdio",
            "--log=" + installer.DataFolderOf(definition),
        }, launch.Arguments);
    }

    [Fact]
    public void DotnetTool_InTheStore_ArgumentsGetThePluginData()
    {
        var installer = Installer();
        var definition = new ServerDefinition
        {
            Id = "csharp", PluginId = "lang-csharp", Languages = { "csharp" },
            DotnetTool = new DotnetToolServer
            {
                Package = "roslyn-language-server", Version = "5.13.0-1.26514.10", Prerelease = true, Command = "roslyn-language-server",
                Args = { "--stdio", "--extensionLogDirectory", "${pluginDir}/logs" },
            },
        };

        Assert.True(definition.IsValid);
        Assert.False(definition.NeedsNode);
        Assert.Equal("roslyn-language-server@5.13.0-1.26514.10", definition.InstallKey);
        Assert.Equal(Path.Combine(_dir, "packages", "dotnet", "roslyn-language-server@5.13.0-1.26514.10"), installer.FolderOf(definition));

        var data = installer.DataFolderOf(definition);
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "roslyn-language-server.exe"), "");
        File.WriteAllText(Path.Combine(data, "ide-packages.txt"), definition.InstallKey);
        installer.AdoptOldCopies(definition, Path.Combine(_dir, "servers"));

        Assert.True(installer.IsInstalled(definition));
        var launch = installer.FindLaunch(definition).Launch!;
        Assert.Equal(Path.Combine(installer.FolderOf(definition), "roslyn-language-server.exe"), launch.FileName);
        Assert.Equal(new[] { "--stdio", "--extensionLogDirectory", data + "/logs" }, launch.Arguments);
    }

    [Fact]
    public void DotnetTool_CmdShim_PointsToTheProgramInTheStore()
    {
        var folder = Path.Combine(_dir, "tool");
        var exe = Path.Combine(folder, ".store", "x", "1.0", "x.win-x64", "1.0", "tools", "net10.0", "win-x64", "x.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "");
        const string shim = "@echo off\r\n\"%~dp0.store\\x\\1.0\\x.win-x64\\1.0\\tools\\net10.0\\win-x64\\x.exe\" %*\r\n";

        Assert.Equal(exe, ServerInstaller.TargetOfShim(shim, folder));
        Assert.Null(ServerInstaller.TargetOfShim("@echo off\r\n\"%~dp0missing.exe\" %*", folder));
        Assert.Null(ServerInstaller.TargetOfShim("@echo off", folder));
    }

    [Fact]
    public void Settings_BySection_DottedPath_Whole_AndUnknown()
    {
        var definition = new ServerDefinition
        {
            Settings = JsonNode.Parse("""
                { "basedpyright": { "analysis": { "typeCheckingMode": "standard" } },
                  "intelephense": { "storage": "${pluginDir}/x", "bin": "${serverDir}/y" } }
                """)!.AsObject(),
        };

        Assert.Equal("standard", definition.SettingsFor("basedpyright.analysis", "C:\\s", "C:\\p")!["typeCheckingMode"]!.GetValue<string>());
        Assert.Equal("C:/p/x", definition.SettingsFor("intelephense", "C:\\s", "C:\\p")!["storage"]!.GetValue<string>());
        Assert.Equal("C:/s/y", definition.SettingsFor("intelephense", "C:\\s", "C:\\p")!["bin"]!.GetValue<string>());
        Assert.NotNull(definition.SettingsFor(null, "C:\\s", "C:\\p")!["basedpyright"]);
        Assert.Null(definition.SettingsFor("python.analysis", "C:\\s", "C:\\p"));
        Assert.Null(new ServerDefinition().SettingsFor("x", "C:\\s", "C:\\p"));
    }

    [Fact]
    public void Server_NeedsAnInstallMethod()
    {
        Assert.False(new ServerDefinition { Id = "x", Languages = { "x" } }.IsValid);
        Assert.False(new ServerDefinition { Id = "x", Languages = { "x" }, DotnetTool = new DotnetToolServer { Package = "p" } }.IsValid);
    }

    [Fact]
    public void EveryPack_ServerDefinitionsAreValid_AndBelongToThePack()
    {
        foreach (var folder in Directory.GetDirectories(Path.Combine(LanguagePackTests.RepoRoot(), "plugins"), "lang-*"))
        {
            var manifest = JsonSerializer.Deserialize<Atoll.Core.Plugins.PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
            var registry = new LanguageRegistry(new[] { new LanguagePack(manifest.Id, folder, manifest.Contributes!) });

            Assert.Equal(manifest.Contributes!.LanguageServers.Count, registry.Servers.Count);
            foreach (var server in registry.Servers)
            {
                Assert.Equal(manifest.Id, server.PluginId);
                Assert.All(server.Languages, l => Assert.NotNull(registry.FindById(l))); // the pack declares the languages it serves
            }
        }
    }
}

/// <summary>Servers published as ready-made programs: download checked by SHA-256, unpacking, launch.</summary>
public sealed class ArchiveServerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-archive-{Guid.NewGuid():N}");

    public ArchiveServerTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Answers every request with the same bytes and counts the requests.</summary>
    private sealed class FakeServer(byte[] body) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    /// <summary>A zip like clangd's: one top folder with bin/clangd.exe and lib/.</summary>
    private static byte[] ClangdLikeZip()
    {
        using var memory = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in new[] { ("clangd_23.1.0/bin/clangd.exe", "program"), ("clangd_23.1.0/lib/clang/23/include/x.h", "header") })
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        }

        return memory.ToArray();
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    private static ServerDefinition Clangd(string sha256) => new()
    {
        Id = "cpp", PluginId = "lang-cpp", Languages = { "c", "cpp" },
        Archive = new ArchiveServer
        {
            Package = "clangd", Version = "23.1.0", Command = "bin/clangd.exe", Args = { "--background-index", "--log=${pluginDir}" },
            Downloads = { [ArchiveServer.PlatformKey()!] = new ArchiveDownload { Url = "https://example.test/clangd-windows-23.1.0.zip", Sha256 = sha256 } },
        },
    };

    private ServerInstaller Installer(HttpMessageHandler handler) =>
        new(Path.Combine(_dir, "plugins"), Path.Combine(_dir, "packages"), new NodeRuntime(Path.Combine(_dir, "runtime")), new HttpClient(handler));

    [Fact]
    public void Definition_IsValid_StoredUnderArchive()
    {
        var definition = Clangd("ab");
        Assert.True(definition.IsValid);
        Assert.False(definition.NeedsNode);
        Assert.Equal("archive", definition.StoreKind);
        Assert.Equal("clangd@23.1.0", definition.InstallKey);
        Assert.Equal(Path.Combine(_dir, "packages", "archive", "clangd@23.1.0"), Installer(new FakeServer([])).FolderOf(definition));
        Assert.NotNull(definition.Archive!.ForThisMachine());

        definition.Archive.Downloads.Clear();
        Assert.False(definition.IsValid);
    }

    [Fact]
    public async Task Install_ChecksTheHash_UnpacksWithoutTheTopFolder_AndLaunches()
    {
        var zip = ClangdLikeZip();
        var installer = Installer(new FakeServer(zip));
        var definition = Clangd(Sha256(zip).ToUpperInvariant()); // case does not matter

        Assert.Null(await installer.InstallAsync(definition, CancellationToken.None));

        var folder = installer.FolderOf(definition);
        Assert.True(installer.IsInstalled(definition));
        Assert.Equal("program", File.ReadAllText(Path.Combine(folder, "bin", "clangd.exe")));
        Assert.True(File.Exists(Path.Combine(folder, "lib", "clang", "23", "include", "x.h")));
        Assert.False(File.Exists(folder + ".download"));

        var launch = installer.FindLaunch(definition).Launch!;
        Assert.Equal(Path.Combine(folder, "bin", "clangd.exe"), launch.FileName);
        Assert.Equal(new[] { "--background-index", "--log=" + installer.DataFolderOf(definition) }, launch.Arguments);
    }

    [Fact]
    public async Task WrongHash_InstallsNothing()
    {
        var installer = Installer(new FakeServer(ClangdLikeZip()));
        var definition = Clangd(new string('0', 64));

        var error = await installer.InstallAsync(definition, CancellationToken.None);

        Assert.Contains("checksum", error);
        Assert.False(installer.IsInstalled(definition));
        Assert.False(File.Exists(Path.Combine(installer.FolderOf(definition), "bin", "clangd.exe")));
        Assert.False(File.Exists(installer.FolderOf(definition) + ".download"));
    }

    [Fact]
    public async Task SecondPlugin_WithTheSameArchive_DownloadsNothing()
    {
        var zip = ClangdLikeZip();
        var server = new FakeServer(zip);
        var installer = Installer(server);
        var cpp = Clangd(Sha256(zip));
        var other = Clangd(Sha256(zip));
        other.PluginId = "lang-other";

        Assert.Null(await installer.InstallAsync(cpp, CancellationToken.None));
        Assert.Null(await installer.InstallAsync(other, CancellationToken.None));

        Assert.Equal(1, server.Requests);
        Assert.Equal(new[] { "lang-other" }, installer.OtherUsersOf(cpp));
    }

    [Fact]
    public void Command_OutsideTheFolder_IsNotStarted()
    {
        var installer = Installer(new FakeServer([]));
        var definition = Clangd("ab");
        definition.Archive!.Command = "../outside.exe";
        var store = Path.Combine(_dir, "packages", "archive");
        Directory.CreateDirectory(store);
        File.WriteAllText(Path.Combine(store, "outside.exe"), ""); // exists, but not in the server's folder

        Assert.Null(installer.FindArchiveExecutable(definition));
    }

    [Fact]
    public void BareExecutable_IsCopiedUnderTheCommandName()
    {
        var file = Path.Combine(_dir, "marksman.download");
        File.WriteAllText(file, "exe");
        Assert.Equal(ArchiveKind.File, VerifiedDownload.KindOf("https://x/releases/download/1/marksman.exe"));
        Assert.Equal(ArchiveKind.TarGz, VerifiedDownload.KindOf("https://x/a.tar.gz?x=1"));
        Assert.Equal(ArchiveKind.Zip, VerifiedDownload.KindOf("https://x/releases/download/v1/php-debug-1.40.2.vsix"));
        Assert.Equal(ArchiveKind.Zip, VerifiedDownload.KindOf("https://files.pythonhosted.org/packages/56/3d/x/debugpy-1.8.22-py2.py3-none-any.whl")); // a wheel is a zip

        VerifiedDownload.Unpack(file, ArchiveKind.File, Path.Combine(_dir, "out"), "marksman.exe");

        Assert.Equal("exe", File.ReadAllText(Path.Combine(_dir, "out", "marksman.exe")));
    }
}

public sealed class AfterInstallTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-after-{Guid.NewGuid():N}");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void CopyStep_PutsFilesWhereThePackageLooks_StaysInsideTheServerFolder()
    {
        var installer = new ServerInstaller(Path.Combine(_dir, "plugins"), Path.Combine(_dir, "packages"), new NodeRuntime(Path.Combine(_dir, "runtime")));
        var definition = new ServerDefinition
        {
            Id = "html", PluginId = "lang-html", Languages = { "html" },
            Npm = new NpmServer { Packages = { "x@1" }, BinPackage = "x" },
            AfterInstall =
            {
                new AfterInstallStep { Copy = "node_modules/typescript/lib", To = "node_modules/node_modules/typescript/lib", Pattern = "lib*.d.ts" },
                new AfterInstallStep { Copy = "node_modules/typescript/lib", To = "../../outside", Pattern = "*" },
            },
        };
        var lib = Path.Combine(installer.FolderOf(definition), "node_modules", "typescript", "lib");
        Directory.CreateDirectory(lib);
        File.WriteAllText(Path.Combine(lib, "lib.dom.d.ts"), "dom");
        File.WriteAllText(Path.Combine(lib, "tsc.js"), "");

        installer.EnsureAfterInstall(definition);
        installer.EnsureAfterInstall(definition); // again: nothing to do

        var target = Path.Combine(installer.FolderOf(definition), "node_modules", "node_modules", "typescript", "lib");
        Assert.Equal("dom", File.ReadAllText(Path.Combine(target, "lib.dom.d.ts")));
        Assert.False(File.Exists(Path.Combine(target, "tsc.js")));
        Assert.False(Directory.Exists(Path.Combine(_dir, "packages", "outside")));
    }
}

/// <summary>docs/SECURITY.md, S6: npm does not run the packages' install scripts unless a server asks for it.</summary>
public class NpmInstallArgumentsTests
{
    [Fact]
    public void Install_scripts_are_off_unless_allowed()
    {
        var npm = new Atoll.Core.Languages.NpmServer { Packages = { "a@1.0.0", "b@2.0.0" }, BinPackage = "a", OmitOptional = true };

        var off = Atoll.Languages.Lsp.ServerInstaller.NpmInstallArguments("npm-cli.js", @"C:\store\a", npm);
        npm.AllowInstallScripts = true;
        var on = Atoll.Languages.Lsp.ServerInstaller.NpmInstallArguments("npm-cli.js", @"C:\store\a", npm);

        Assert.Equal(["npm-cli.js", "install", "--no-audit", "--no-fund", "--loglevel=error", "--prefix", @"C:\store\a",
            "a@1.0.0", "b@2.0.0", "--omit=optional", "--ignore-scripts"], off);
        Assert.DoesNotContain("--ignore-scripts", on);
    }
}
