using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Languages;
using Atoll.Core.Toolchain;
using Atoll.Languages.Tools;
using Xunit;

namespace Atoll.Languages.Tests;

/// <summary>Installing a plugin's tool: download checked by SHA-256, unpacking, the stamp written last.</summary>
public sealed class ToolInstallerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"atoll-tool-install-{Guid.NewGuid():N}");

    public ToolInstallerTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class FakeServer(byte[] body) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    private static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        }

        return memory.ToArray();
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    private static ToolDefinition Cmake(string sha256) => new()
    {
        Id = "cmake", Name = "CMake", Version = "4.2.0", Executable = "bin/cmake.exe",
        Downloads = { [ArchiveServer.PlatformKey()!] = new ArchiveDownload { Url = "https://example.test/cmake-4.2.0-windows-x86_64.zip", Sha256 = sha256 } },
    };

    [Fact]
    public async Task Install_UnpacksWithoutTopFolder_WritesStamp()
    {
        var zip = Zip(("cmake-4.2.0-windows-x86_64/bin/cmake.exe", "program"), ("cmake-4.2.0-windows-x86_64/share/x.txt", "data"));
        var server = new FakeServer(zip);
        var store = new ToolStore(Path.Combine(_dir, "tools"));
        var installer = new ToolInstaller(store, new HttpClient(server));
        long received = 0;

        Assert.Null(await installer.InstallAsync(Cmake(Sha256(zip)), new SyncProgress(b => received = b), CancellationToken.None));

        var tool = Assert.Single(store.Installed());
        Assert.Equal(Path.Combine(_dir, "tools", "cmake@4.2.0", "bin", "cmake.exe"), tool.Executable);
        Assert.Equal(new[] { Path.Combine(_dir, "tools", "cmake@4.2.0", "bin") }, tool.PathFolders);
        Assert.True(File.Exists(Path.Combine(_dir, "tools", "cmake@4.2.0", "share", "x.txt")));
        Assert.Equal(zip.Length, received);
        Assert.False(File.Exists(Path.Combine(_dir, "tools", "cmake@4.2.0.download")));

        // Installed already: nothing is downloaded again.
        Assert.Null(await installer.InstallAsync(Cmake(Sha256(zip)), null, CancellationToken.None));
        Assert.Equal(1, server.Requests);
    }

    private sealed class FakeFiles(System.Collections.Generic.Dictionary<string, byte[]> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(files.TryGetValue(request.RequestUri!.ToString(), out var body)
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task Install_Parts_AreUnpackedIntoTheirFolders_AndCheckedEachByItsChecksum()
    {
        var main = Zip(("PHP_CodeSniffer-3.13.6/bin/phpcs", "php"), ("PHP_CodeSniffer-3.13.6/autoload.php", ""));
        var wpcs = Zip(("WordPress-Coding-Standards-3.4.1/WordPress/ruleset.xml", "<ruleset/>"));
        var utils = Zip(("PHPCSUtils-1.2.3/PHPCSUtils/ruleset.xml", "<ruleset/>"));
        var files = new System.Collections.Generic.Dictionary<string, byte[]>
        {
            ["https://example.test/phpcs.zip"] = main, ["https://example.test/wpcs.zip"] = wpcs, ["https://example.test/utils.zip"] = utils,
        };
        ToolDefinition Definition(string utilsSha) => new()
        {
            Id = "phpcs", Name = "PHP_CodeSniffer", Version = "3.13.6", Executable = "bin/phpcs",
            Downloads = { [ArchiveServer.PlatformKey()!] = new ArchiveDownload { Url = "https://example.test/phpcs.zip", Sha256 = Sha256(main), Size = main.Length } },
            Parts =
            {
                new ToolPart { Path = "standards/wpcs", Url = "https://example.test/wpcs.zip", Sha256 = Sha256(wpcs), Size = wpcs.Length },
                new ToolPart { Path = "standards/phpcsutils", Url = "https://example.test/utils.zip", Sha256 = utilsSha, Size = utils.Length },
            },
            Files = { new ToolFile { Path = "CodeSniffer.conf", Lines = { "<?php $phpCodeSnifferConfig = ['installed_paths' => 'standards/wpcs,standards/phpcsutils']; ?>" } } },
        };

        var store = new ToolStore(Path.Combine(_dir, "tools"));
        var installer = new ToolInstaller(store, new HttpClient(new FakeFiles(files)));
        Assert.Equal(main.Length + wpcs.Length + utils.Length, Definition(Sha256(utils)).ApproxSize);

        // One part fails its checksum: nothing stays behind.
        Assert.Contains("checksum", await installer.InstallAsync(Definition(new string('0', 64)), null, CancellationToken.None));
        Assert.Empty(store.Installed());
        Assert.False(Directory.Exists(Path.Combine(_dir, "tools", "phpcs@3.13.6")));

        long received = 0;
        Assert.Null(await installer.InstallAsync(Definition(Sha256(utils)), new SyncProgress(b => received = b), CancellationToken.None));
        var folder = Path.Combine(_dir, "tools", "phpcs@3.13.6");
        Assert.True(File.Exists(Path.Combine(folder, "bin", "phpcs")));
        Assert.True(File.Exists(Path.Combine(folder, "standards", "wpcs", "WordPress", "ruleset.xml")));
        Assert.True(File.Exists(Path.Combine(folder, "standards", "phpcsutils", "PHPCSUtils", "ruleset.xml")));
        Assert.True(File.Exists(Path.Combine(folder, "CodeSniffer.conf")));
        Assert.Equal(main.Length + wpcs.Length + utils.Length, received);
        Assert.Single(store.Installed());
    }

    [Fact]
    public void Parts_MustStayInsideTheFolder_AndBeChecked()
    {
        Assert.True(new ToolPart { Path = "standards/wpcs", Url = "https://x/a.zip", Sha256 = new string('a', 64) }.IsValid);
        Assert.False(new ToolPart { Path = "../wpcs", Url = "https://x/a.zip", Sha256 = new string('a', 64) }.IsValid);
        Assert.False(new ToolPart { Path = "wpcs", Url = "http://x/a.zip", Sha256 = new string('a', 64) }.IsValid);
        Assert.False(new ToolPart { Path = "wpcs", Url = "https://x/a.zip", Sha256 = "" }.IsValid);
    }

    [Fact]
    public async Task Install_WrongChecksum_LeavesNothing()
    {
        var zip = Zip(("bin/cmake.exe", "program"));
        var store = new ToolStore(Path.Combine(_dir, "tools"));
        var error = await new ToolInstaller(store, new HttpClient(new FakeServer(zip))).InstallAsync(Cmake(new string('0', 64)), null, CancellationToken.None);

        Assert.Contains("checksum", error);
        Assert.Empty(store.Installed());
        Assert.False(Directory.Exists(Path.Combine(_dir, "tools", "cmake@4.2.0")));
    }

    [Fact]
    public async Task Install_ArchiveWithoutProgram_IsNotInstalled()
    {
        var zip = Zip(("readme.txt", "no program here"));
        var store = new ToolStore(Path.Combine(_dir, "tools"));
        var error = await new ToolInstaller(store, new HttpClient(new FakeServer(zip))).InstallAsync(Cmake(Sha256(zip)), null, CancellationToken.None);

        Assert.Contains("bin/cmake.exe", error);
        Assert.Empty(store.Installed());
        Assert.False(Directory.Exists(Path.Combine(_dir, "tools", "cmake@4.2.0"))); // nothing half-installed stays behind
    }

    [Fact]
    public void MoveSoon_FolderHeldOpen_IsCopiedInstead()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var source = Path.Combine(_dir, "src");
        Directory.CreateDirectory(Path.Combine(source, "sub"));
        File.WriteAllText(Path.Combine(source, "sub", "a.txt"), "a");
        File.WriteAllText(Path.Combine(source, "b.txt"), "b");
        var destination = Path.Combine(_dir, "dst");

        // Like an antivirus scanning a new file: open, without sharing delete — the folder cannot be renamed.
        using (new FileStream(Path.Combine(source, "b.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Atoll.Languages.Lsp.VerifiedDownload.MoveSoon(source, destination);
        }

        Assert.Equal("a", File.ReadAllText(Path.Combine(destination, "sub", "a.txt")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(destination, "b.txt")));
    }

    [Fact]
    public async Task Install_NotPublishedForThisMachine()
    {
        var definition = Cmake("ab");
        definition.Downloads.Clear();
        definition.Downloads["plan9-mips"] = new ArchiveDownload { Url = "https://example.test/x.zip", Sha256 = "ab" };
        var server = new FakeServer(Array.Empty<byte>());
        var error = await new ToolInstaller(new ToolStore(Path.Combine(_dir, "tools")), new HttpClient(server)).InstallAsync(definition, null, CancellationToken.None);

        Assert.Contains("not released", error);
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public async Task Install_BareProgram()
    {
        var program = "MZ fake"u8.ToArray();
        var definition = new ToolDefinition
        {
            Id = "ninja", Version = "1.13.1", Executable = "ninja.exe",
            Downloads = { [ArchiveServer.PlatformKey()!] = new ArchiveDownload { Url = "https://example.test/ninja.exe", Sha256 = Sha256(program) } },
        };
        var store = new ToolStore(Path.Combine(_dir, "tools"));
        Assert.Null(await new ToolInstaller(store, new HttpClient(new FakeServer(program))).InstallAsync(definition, null, CancellationToken.None));
        Assert.Equal(Path.Combine(_dir, "tools", "ninja@1.13.1", "ninja.exe"), Assert.Single(store.Installed()).Executable);
    }

    [Fact]
    public async Task Install_WritesFiles_KeepsUserChanges_AndLaunchers()
    {
        var zip = Zip(("php.exe", "program"), ("ext/php_curl.dll", "dll"));
        var definition = new ToolDefinition
        {
            Id = "php", Version = "8.6.0", Executable = "php.exe",
            Files = { new ToolFile { Path = "php.ini", Lines = { "extension_dir = \"${toolDir}\\ext\"", "extension=curl" } } },
            Launchers = { new ToolLauncher { Name = "phpx", Command = "${toolDir}/php.exe", Args = { "-n" } } },
            Downloads = { [ArchiveServer.PlatformKey()!] = new ArchiveDownload { Url = "https://example.test/php.zip", Sha256 = Sha256(zip) } },
        };
        var store = new ToolStore(Path.Combine(_dir, "tools"));
        Assert.Null(await new ToolInstaller(store, new HttpClient(new FakeServer(zip))).InstallAsync(definition, null, CancellationToken.None));

        var folder = Path.Combine(_dir, "tools", "php@8.6.0");
        var ini = File.ReadAllText(Path.Combine(folder, "php.ini"));
        Assert.Contains($"extension_dir = \"{folder}\\ext\"", ini);
        Assert.Contains("extension=curl", ini);
        Assert.Equal($"@echo off\r\n\"{folder}\\php.exe\" \"-n\" %*\r\n", File.ReadAllText(Path.Combine(folder, "phpx.cmd")));
        Assert.StartsWith("#!/bin/sh\nexec '", File.ReadAllText(Path.Combine(folder, "phpx")));

        // Installed again over a changed php.ini (the stamp removed): the user's file stays.
        File.WriteAllText(Path.Combine(folder, "php.ini"), "mine");
        File.Delete(Path.Combine(folder, ToolStore.StampFile));
        Assert.Null(await new ToolInstaller(store, new HttpClient(new FakeServer(zip))).InstallAsync(definition, null, CancellationToken.None));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, "php.ini")));
    }

    [Fact]
    public void Launchers_Text()
    {
        var launcher = new ToolLauncher { Name = "composer", Command = "php", Args = { "${toolDir}/composer.phar" } };
        Assert.Equal("@echo off\r\n\"php\" \"C:\\t\\composer@2\\composer.phar\" %*\r\n", ToolDefinition.CmdLauncher(launcher, @"C:\t\composer@2"));
        Assert.Equal("#!/bin/sh\nexec 'php' 'C:/t/composer@2/composer.phar' \"$@\"\n", ToolDefinition.ShLauncher(launcher, @"C:\t\composer@2"));
        Assert.Equal("#!/bin/sh\nexec 'php' 'C:/it'\\''s/x' \"$@\"\n",
            ToolDefinition.ShLauncher(new ToolLauncher { Command = "php", Args = { "${toolDir}/x" } }, "C:/it's"));
    }

    [Fact]
    public void Definition_BadLauncherOrFile_IsInvalid()
    {
        var definition = Cmake("ab");
        definition.Launchers.Add(new ToolLauncher { Name = "../x", Command = "php" });
        Assert.False(definition.IsValid);
        definition.Launchers.Clear();
        definition.Files.Add(new ToolFile { Path = "../php.ini" });
        Assert.False(definition.IsValid);
    }

    /// <summary>Every runner of a language plugin is complete and runs a language that plugin declares.</summary>
    [Fact]
    public void EveryPack_RunnersAreValid()
    {
        var options = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true,
        };
        var languages = new System.Collections.Generic.HashSet<string>();
        foreach (var folder in Directory.GetDirectories(Path.Combine(LanguagePackTests.RepoRoot(), "plugins"), "lang-*"))
        {
            var manifest = System.Text.Json.JsonSerializer.Deserialize<Atoll.Core.Plugins.PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), options)!;
            var contributes = manifest.Contributes!;
            foreach (var runner in contributes.Runners)
            {
                Assert.True(runner.IsValid, $"{manifest.Id}: {runner.Language}");
                Assert.Contains(contributes.Languages, l => l.Id == runner.Language);
                Assert.True(languages.Add(runner.Language), $"{runner.Language} has two runners");
                // A file runner runs the file, or builds it first (per compiler for C/C++).
                var words = runner.Args.Concat(runner.Build?.Args ?? new()).Concat(runner.Compilers.Values.SelectMany(c => c.Args));
                Assert.Contains("${file}", string.Join(" ", words));
                Assert.All(runner.Compilers.Keys, k => Assert.Contains(k, new[] { Atoll.Core.Toolchain.CppCompilers.Free, Atoll.Core.Toolchain.CppCompilers.Msvc }));
            }
        }

        Assert.Contains("python", languages);
        Assert.Contains("csharp", languages);
    }

    /// <summary>Every tool a language plugin declares can be installed: valid, with a checksum and a size for win-x64.</summary>
    [Fact]
    public void EveryPack_ToolsAreComplete()
    {
        var options = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true,
        };
        var count = 0;
        foreach (var folder in Directory.GetDirectories(Path.Combine(LanguagePackTests.RepoRoot(), "plugins"), "lang-*"))
        {
            var manifest = System.Text.Json.JsonSerializer.Deserialize<Atoll.Core.Plugins.PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), options)!;
            var tools = manifest.Contributes?.Tools ?? new();
            var ids = tools.Select(t => t.Id).ToHashSet();
            foreach (var tool in tools)
            {
                count++;
                Assert.True(tool.IsValid, $"{manifest.Id}: {tool.Id}");
                if (tool.Releases is { } releases)
                {
                    Assert.True(releases.IsValid, $"{tool.Id}: releases");
                    Assert.True(releases.Size > 0, $"{tool.Id}: approximate size");
                    continue;
                }

                var download = tool.Downloads["win-x64"];
                Assert.Matches("^[0-9a-f]{64}$", download.Sha256);
                Assert.StartsWith("https://", download.Url);
                Assert.True(download.Size > 0, $"{tool.Id}: size");
                Assert.All(tool.Requires, r => Assert.Contains(r, ids)); // what it needs comes from the same plugin
            }
        }

        Assert.True(count > 0);
    }

    /// <summary>The shape of builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json (shortened).</summary>
    private static string DotnetMetadata(string url, string hash) => $$"""
        {
          "channel-version": "10.0", "latest-sdk": "10.0.404",
          "releases": [
            {
              "release-version": "10.0.15",
              "sdk": { "version": "10.0.404", "files": [] },
              "sdks": [
                { "version": "10.0.404", "files": [
                  { "name": "dotnet-sdk-win-x64.exe", "rid": "win-x64", "url": "https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.404/dotnet-sdk-10.0.404-win-x64.exe", "hash": "{{hash}}" },
                  { "name": "dotnet-sdk-win-x64.zip", "rid": "win-x64", "url": "{{url}}", "hash": "{{hash}}" },
                  { "name": "dotnet-sdk-win-arm64.zip", "rid": "win-arm64", "url": "{{url.Replace("x64", "arm64")}}", "hash": "{{hash}}" }
                ] },
                { "version": "10.0.115", "files": [
                  { "name": "dotnet-sdk-win-x64.zip", "rid": "win-x64", "url": "https://builds.dotnet.microsoft.com/old.zip", "hash": "{{hash}}" }
                ] }
              ]
            }
          ]
        }
        """;

    [Fact]
    public void DotnetMetadata_LatestSdkZip()
    {
        var hash = new string('a', 128);
        var url = "https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.404/dotnet-sdk-10.0.404-win-x64.zip";
        var release = DotnetReleases.PickLatestSdk(DotnetMetadata(url, hash), "win-x64")!;
        Assert.Equal("10.0.404", release.Version);
        Assert.Equal(url, release.Url); // the .zip, not the installer .exe
        Assert.Equal(hash, release.Sha512);
        Assert.EndsWith("arm64.zip", DotnetReleases.PickLatestSdk(DotnetMetadata(url, hash), "win-arm64")!.Url);
        Assert.Null(DotnetReleases.PickLatestSdk(DotnetMetadata(url, hash), "linux-riscv64"));

        // A link to another host or a short hash is not taken.
        Assert.Null(DotnetReleases.PickLatestSdk(DotnetMetadata("https://evil.example/dotnet-sdk-win-x64.zip", hash), "win-x64"));
        Assert.Null(DotnetReleases.PickLatestSdk(DotnetMetadata("http://builds.dotnet.microsoft.com/x.zip", hash), "win-x64"));
        Assert.Null(DotnetReleases.PickLatestSdk(DotnetMetadata(url, new string('a', 64)), "win-x64"));
    }

    /// <summary>Answers the metadata URL with JSON, HEAD with a size and everything else with the archive.</summary>
    private sealed class DotnetServer(string metadata, byte[] zip) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            if (request.RequestUri!.AbsolutePath.EndsWith("releases.json", StringComparison.Ordinal))
            {
                response.Content = new StringContent(metadata);
            }
            else
            {
                response.Content = new ByteArrayContent(request.Method == HttpMethod.Head ? Array.Empty<byte>() : zip);
                response.Content.Headers.ContentLength = zip.Length;
            }

            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task Channel_ResolvedThenInstalled_CheckedBySha512()
    {
        var zip = Zip(("dotnet.exe", "program"), ("sdk/10.0.404/x.dll", "dll"));
        var sha512 = Convert.ToHexString(System.Security.Cryptography.SHA512.HashData(zip)).ToLowerInvariant();
        var url = $"https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.404/dotnet-sdk-10.0.404-{ArchiveServer.PlatformKey()}.zip";
        var metadata = DotnetMetadata(url, sha512).Replace("\"rid\": \"win-x64\"", $"\"rid\": \"{ArchiveServer.PlatformKey()}\"");
        var definition = new ToolDefinition
        {
            Id = "dotnet", Name = ".NET SDK", Version = "10.0", Executable = "dotnet.exe", MinVersion = "10.0",
            Env = { ["DOTNET_ROOT"] = "${toolDir}" },
            Releases = new ToolReleases { Kind = "dotnet-sdk", Channel = "10.0", Size = 300_000_000 },
        };
        Assert.True(definition.IsValid);
        Assert.True(definition.CanDownload);
        Assert.Equal(300_000_000, definition.ApproxSize);

        var store = new ToolStore(Path.Combine(_dir, "tools"));
        var installer = new ToolInstaller(store, new HttpClient(new DotnetServer(metadata, zip)));
        var (release, error) = await installer.ResolveAsync(definition, CancellationToken.None);
        Assert.Null(error);
        Assert.Equal("10.0.404", release!.Version);
        Assert.Equal(zip.Length, release.ForThisMachine()!.Size);
        Assert.Equal("${toolDir}", release.Env["DOTNET_ROOT"]);

        Assert.Null(await installer.InstallAsync(release, null, CancellationToken.None));
        var tool = Assert.Single(store.Installed());
        Assert.Equal("10.0.404", tool.Version);
        Assert.Equal(Path.Combine(_dir, "tools", "dotnet@10.0.404"), tool.Env["DOTNET_ROOT"]);

        // The channel description finds this copy: another version of the IDE's own, new enough.
        var status = await ToolResolver.ResolveAsync(definition, store, new ToolchainLookup
        {
            FileExists = _ => false, DirectoryExists = _ => false, GetDirectories = _ => Array.Empty<string>(),
            GetEnvironment = _ => null, Run = (_, _, _, _) => Task.FromResult<ProcessOutput?>(null),
        });
        Assert.Equal(ToolSource.Ide, status.Source);
        Assert.Equal("10.0.404", status.Version);

        // A wrong SHA-512 in the metadata: nothing is installed.
        var other = new ToolStore(Path.Combine(_dir, "other"));
        var bad = new ToolInstaller(other, new HttpClient(new DotnetServer(metadata.Replace(sha512, new string('0', 128)), zip)));
        var (badRelease, _) = await bad.ResolveAsync(definition, CancellationToken.None);
        Assert.Contains("checksum", await bad.InstallAsync(badRelease!, null, CancellationToken.None));
        Assert.Empty(other.Installed());
    }

    /// <summary>The shape of www.python.org/ftp/python/index-windows.json (shortened).</summary>
    private static string PythonIndex(string sha256, string host = "www.python.org") => $$"""
        {
          "versions": [
            { "id": "pythoncore-3.16-64", "sort-version": "3.16.0a2", "tag": "3.16-dev-64", "url": "https://{{host}}/ftp/python/3.16.0/python-3.16.0a2-amd64.zip", "hash": { "sha256": "{{sha256}}" } },
            { "id": "pythoncore-3.15-64", "sort-version": "3.15.10", "tag": "3.15-64", "url": "https://{{host}}/ftp/python/3.15.10/python-3.15.10-amd64.zip", "hash": { "sha256": "{{sha256}}" } },
            { "id": "pythoncore-3.15-64", "sort-version": "3.15.9", "tag": "3.15-64", "url": "https://{{host}}/ftp/python/3.15.9/python-3.15.9-amd64.zip", "hash": { "sha256": "{{sha256}}" } },
            { "id": "pythoncore-3.15t-64", "sort-version": "3.15.11", "tag": "3.15t-64", "url": "https://{{host}}/ftp/python/3.15.11/python-3.15.11t-amd64.zip", "hash": { "sha256": "{{sha256}}" } },
            { "id": "pythoncore-3.15-64", "sort-version": "3.15.11rc1", "tag": "3.15-dev-64", "url": "https://{{host}}/ftp/python/3.15.11/python-3.15.11rc1-amd64.zip", "hash": { "sha256": "{{sha256}}" } },
            { "id": "pythoncore-3.15-arm64", "sort-version": "3.15.10", "tag": "3.15-arm64", "url": "https://{{host}}/ftp/python/3.15.10/python-3.15.10-arm64.zip", "hash": { "sha256": "{{sha256}}" } }
          ],
          "next": "index-windows-recent.json"
        }
        """;

    [Fact]
    public void PythonIndex_NewestStableOfTheBranch()
    {
        var sha = new string('b', 64);
        var (release, next) = PythonReleases.Pick(PythonIndex(sha), "3.15", "64");
        Assert.Equal("3.15.10", release!.Version); // not 3.15.11rc1 (dev), not 3.15t (free-threaded), 3.15.10 > 3.15.9
        Assert.EndsWith("python-3.15.10-amd64.zip", release.Url);
        Assert.Equal(sha, release.Sha256);
        Assert.Equal("index-windows-recent.json", next);
        Assert.EndsWith("arm64.zip", PythonReleases.Pick(PythonIndex(sha), "3.15", "arm64").Release!.Url);
        Assert.Null(PythonReleases.Pick(PythonIndex(sha), "3.9", "64").Release);
        Assert.Null(PythonReleases.Pick(PythonIndex(sha, "evil.example"), "3.15", "64").Release);
        Assert.Null(PythonReleases.Pick(PythonIndex(new string('b', 128)), "3.15", "64").Release);
    }

    /// <summary>The index for GET of index-windows.json, a size for HEAD, the archive otherwise.</summary>
    private sealed class PythonServer(string index, byte[] zip) : HttpMessageHandler
    {
        public List<string> Asked { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.AbsolutePath);
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            if (request.RequestUri.AbsolutePath.EndsWith(".json", StringComparison.Ordinal))
            {
                response.Content = new StringContent(request.RequestUri.AbsolutePath.EndsWith("recent.json", StringComparison.Ordinal) ? """{ "versions": [] }""" : index);
            }
            else
            {
                response.Content = new ByteArrayContent(request.Method == HttpMethod.Head ? Array.Empty<byte>() : zip);
                response.Content.Headers.ContentLength = zip.Length;
            }

            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task Python_ResolvedAndInstalled_WithPipLauncher()
    {
        var zip = Zip(("python.exe", "program"), ("Lib/site-packages/pip/__init__.py", ""));
        var sha256 = Sha256(zip);
        var arch = PythonReleases.ArchitectureSuffix(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture)!;
        var index = PythonIndex(sha256).Replace("-64\"", $"-{arch}\"").Replace("3.15-arm64", "3.15-skip");
        var definition = new ToolDefinition
        {
            Id = "python", Name = "Python", Version = "3.15", Executable = "python.exe", Path = { ".", "Scripts" },
            Launchers = { new ToolLauncher { Name = "pip", Command = "${toolDir}/python.exe", Args = { "-m", "pip" } } },
            Releases = new ToolReleases { Kind = "python", Channel = "3.15", Size = 37_000_000 },
        };
        Assert.True(definition.IsValid);
        Assert.Equal("www.python.org", definition.Releases.Host);

        var store = new ToolStore(Path.Combine(_dir, "tools"));
        var server = new PythonServer(index, zip);
        var installer = new ToolInstaller(store, new HttpClient(server));
        var (release, error) = await installer.ResolveAsync(definition, CancellationToken.None);
        Assert.Null(error);
        Assert.Equal("3.15.10", release!.Version);
        Assert.Null(await installer.InstallAsync(release, null, CancellationToken.None));

        var tool = Assert.Single(store.Installed());
        var folder = Path.Combine(_dir, "tools", "python@3.15.10");
        Assert.Equal(new[] { folder, Path.Combine(folder, "Scripts") }, tool.PathFolders);
        Assert.Equal($"@echo off\r\n\"{folder}\\python.exe\" \"-m\" \"pip\" %*\r\n", File.ReadAllText(Path.Combine(folder, "pip.cmd")));

        // Not found on the first page: the "next" page is asked, then a clear error.
        var (missing, problem) = await new ToolInstaller(store, new HttpClient(new PythonServer(index, zip)))
            .ResolveAsync(new ToolDefinition { Id = "python", Name = "Python", Version = "3.9", Executable = "python.exe", Releases = new ToolReleases { Kind = "python", Channel = "3.9" } },
                CancellationToken.None);
        Assert.Null(missing);
        Assert.Contains("has no Python 3.9", problem);
    }

    [Fact]
    public void Releases_BadChannel_IsInvalid()
    {
        var definition = new ToolDefinition { Id = "dotnet", Version = "10.0", Executable = "dotnet.exe", Releases = new ToolReleases { Kind = "dotnet-sdk", Channel = "../10" } };
        Assert.False(definition.IsValid);
        definition.Releases = new ToolReleases { Kind = "npm", Channel = "10.0" };
        Assert.False(definition.IsValid);
    }

    /// <summary>Progress&lt;T&gt; posts to the thread pool; this one reports at once.</summary>
    private sealed class SyncProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
