using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Atoll.Core.Languages;
using Atoll.Languages.Lsp;
using Atoll.Core.Plugins;
using Atoll.Sdk;

namespace Atoll.Languages.Tests;

/// <summary>docs/SECURITY.md, S6: npm servers are installed from the plugin's lock with "npm ci".</summary>
public class NpmLockTests : IDisposable
{
    /// <summary>
    /// Packages known to have an install script, checked to work without it (scripts never run unless a server
    /// allows them): core-js and protobufjs only print a banner, fsevents is for macOS and optional.
    /// A new one fails the test until someone checks what its script does.
    /// </summary>
    internal static readonly string[] ReviewedInstallScripts = ["core-js", "protobufjs", "fsevents"];

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "atoll-npmlock-" + Guid.NewGuid().ToString("N"));

    public NpmLockTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string WriteLock(string json)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        return path;
    }

    private const string GoodLock = """
        {
          "name": "atoll-server",
          "lockfileVersion": 3,
          "requires": true,
          "packages": {
            "": { "name": "atoll-server", "dependencies": { "@scope/server": "1.2.3", "helper": "4.0.0" } },
            "node_modules/@scope/server": {
              "version": "1.2.3",
              "resolved": "https://registry.npmjs.org/@scope/server/-/server-1.2.3.tgz",
              "integrity": "sha512-AAAA",
              "license": "MIT"
            },
            "node_modules/helper": {
              "version": "4.0.0",
              "resolved": "https://registry.npmjs.org/helper/-/helper-4.0.0.tgz",
              "integrity": "sha512-BBBB",
              "hasInstallScript": true
            }
          }
        }
        """;

    private static NpmServer Server(params string[] packages) => new() { Packages = packages.ToList(), BinPackage = "x" };

    [Fact]
    public void A_lock_for_the_servers_packages_has_no_problems()
    {
        var (npmLock, problem) = NpmLock.Load(WriteLock(GoodLock));

        Assert.Null(problem);
        Assert.Empty(npmLock!.Problems(Server("@scope/server@1.2.3", "helper@4.0.0")));
        Assert.Equal(["node_modules/helper"], npmLock.PackagesWithInstallScripts);
        Assert.Equal(12, npmLock.Hash.Length);
    }

    [Fact]
    public void Other_packages_or_versions_do_not_match()
    {
        var npmLock = NpmLock.Load(WriteLock(GoodLock)).Lock!;

        Assert.Single(npmLock.Problems(Server("@scope/server@1.2.4", "helper@4.0.0")));
        Assert.Single(npmLock.Problems(Server("@scope/server@1.2.3")));
        Assert.Single(npmLock.Problems(Server("@scope/server@1.2.3", "helper@4.0.0", "extra@1.0.0")));
    }

    [Fact]
    public void Packages_from_elsewhere_without_a_hash_or_linked_are_refused()
    {
        var root = JsonNode.Parse(GoodLock)!.AsObject();
        var packages = root["packages"]!.AsObject();
        packages["node_modules/helper"]!["resolved"] = "https://evil.example/helper-4.0.0.tgz";
        packages["node_modules/@scope/server"]!.AsObject().Remove("integrity");
        packages["node_modules/linked"] = new JsonObject { ["resolved"] = "../linked", ["link"] = true };

        var problems = NpmLock.Load(WriteLock(root.ToJsonString())).Lock!.Problems(Server("@scope/server@1.2.3", "helper@4.0.0"));

        Assert.Equal(3, problems.Count);
    }

    [Fact]
    public void An_old_lock_format_or_a_broken_file_is_refused()
    {
        var root = JsonNode.Parse(GoodLock)!.AsObject();
        root["lockfileVersion"] = 1;
        Assert.Single(NpmLock.Load(WriteLock(root.ToJsonString())).Lock!.Problems(Server("@scope/server@1.2.3", "helper@4.0.0")));

        var (broken, problem) = NpmLock.Load(WriteLock("{ not json"));
        Assert.Null(broken);
        Assert.NotNull(problem);
        Assert.Null(NpmLock.Load(Path.Combine(_dir, "missing.json")).Lock);
    }

    [Fact]
    public void The_package_json_matches_the_lock()
    {
        var json = JsonNode.Parse(NpmLock.Load(WriteLock(GoodLock)).Lock!.PackageJson())!;

        Assert.Equal("atoll-server", json["name"]!.GetValue<string>());
        Assert.Equal("1.2.3", json["dependencies"]!["@scope/server"]!.GetValue<string>());
        Assert.Equal("4.0.0", json["dependencies"]!["helper"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("@scope/name@1.2.3", "@scope/name", "1.2.3")]
    [InlineData("name@1.2.3", "name", "1.2.3")]
    [InlineData("@scope/name", "@scope/name", "")]
    [InlineData("name", "name", "")]
    public void Package_names_and_versions_are_split_at_the_last_at(string package, string name, string version) =>
        Assert.Equal((name, version), NpmLock.SplitPackage(package));

    [Fact]
    public void With_a_lock_npm_ci_installs_the_locked_tree()
    {
        var npm = Server("a@1.0.0", "b@2.0.0");
        npm.LockPath = WriteLock(GoodLock);

        var arguments = ServerInstaller.NpmInstallArguments("npm-cli.js", @"C:\store\a", npm);

        Assert.Equal(["npm-cli.js", "ci", "--no-audit", "--no-fund", "--loglevel=error", "--prefix", @"C:\store\a", "--ignore-scripts"], arguments);
    }

    [Fact]
    public void A_lock_gets_its_own_store_folder()
    {
        var plain = new ServerDefinition { Id = "s", Languages = { "x" }, Npm = Server("@scope/server@1.2.3", "helper@4.0.0") };
        var locked = new ServerDefinition { Id = "s", Languages = { "x" }, Npm = Server("@scope/server@1.2.3", "helper@4.0.0") };
        var path = WriteLock(GoodLock);
        locked.Npm!.LockPath = path;
        var installer = new ServerInstaller(Path.Combine(_dir, "plugins"), Path.Combine(_dir, "packages"), new NodeRuntime(Path.Combine(_dir, "node")));

        Assert.Equal(plain.PackageList, locked.PackageList);
        Assert.Equal($"{plain.PackageList} lock-{NpmLock.Load(path).Lock!.Hash}", locked.InstallKey);
        Assert.NotEqual(installer.FolderOf(plain), installer.FolderOf(locked));
    }

    public static TheoryData<string> PluginsWithNpmServers()
    {
        var data = new TheoryData<string>();
        foreach (var folder in Directory.GetDirectories(Path.Combine(LanguagePackTests.RepoRoot(), "plugins"), "lang-*").OrderBy(f => f))
        {
            if (File.ReadAllText(Path.Combine(folder, "plugin.json")).Contains("\"npm\""))
            {
                data.Add(Path.GetFileName(folder));
            }
        }

        return data;
    }

    /// <summary>Every npm server of a language plugin has a lock that matches its packages and passes the checks.</summary>
    [Theory]
    [MemberData(nameof(PluginsWithNpmServers))]
    public void Every_npm_server_of_a_language_plugin_is_locked(string folderName)
    {
        var folder = Path.Combine(LanguagePackTests.RepoRoot(), "plugins", folderName);
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
        var registry = new LanguageRegistry(new[] { new LanguagePack(manifest.Id, folder, manifest.Contributes!) });

        var servers = registry.Servers.Where(s => s.Npm is not null).ToList();
        Assert.NotEmpty(servers);
        foreach (var server in servers)
        {
            AssertLocked(server);
        }
    }

    /// <summary>The checks the installer makes, plus: every package with an install script has been looked at.</summary>
    internal static void AssertLocked(ServerDefinition server)
    {
        var npm = server.Npm!;
        Assert.True(npm.LockPath is not null, $"{server.Id}: no lock (make one with tools/lock_servers.py)");
        var (npmLock, problem) = NpmLock.Load(npm.LockPath!);
        Assert.True(npmLock is not null, $"{server.Id}: {problem}");
        var problems = npmLock!.Problems(npm);
        Assert.True(problems.Count == 0, $"{server.Id}: {string.Join("; ", problems)} — run tools/lock_servers.py");

        var unreviewed = npmLock.PackagesWithInstallScripts
            .Where(p => !ReviewedInstallScripts.Contains(p[(p.LastIndexOf("node_modules/", StringComparison.Ordinal) + "node_modules/".Length)..]))
            .ToList();
        Assert.True(unreviewed.Count == 0 || npm.AllowInstallScripts,
            $"{server.Id}: install scripts not checked yet: {string.Join(", ", unreviewed)}");
    }
}
