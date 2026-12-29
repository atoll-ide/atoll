using System.IO;
using System.Linq;
using System.Text.Json;
using Atoll.Core.Debugging;
using Atoll.Core.Languages;
using Atoll.Core.Plugins;
using Atoll.Sdk;

namespace Atoll.Languages.Tests;

/// <summary>The language plugins in the repository: manifests read, every file they name exists and parses.</summary>
public class LanguagePackTests
{
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonDocumentOptions JsoncOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Atoll.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Atoll.slnx not found above the test folder");
    }

    public static TheoryData<string> PackFolders()
    {
        var data = new TheoryData<string>();
        foreach (var folder in Directory.GetDirectories(Path.Combine(RepoRoot(), "plugins"), "lang-*").OrderBy(f => f))
        {
            data.Add(Path.GetFileName(folder));
        }

        data.Add("web-tools"); // servers for the languages of other plugins

        return data;
    }

    [Theory]
    [MemberData(nameof(PackFolders))]
    public void Pack_IsValid(string folderName)
    {
        var folder = Path.Combine(RepoRoot(), "plugins", folderName);
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), ManifestOptions)!;

        Assert.Equal(folderName, manifest.Id);
        Assert.False(manifest.HasCode);
        Assert.Equal(folderName != "web-tools", manifest.IsLanguagePack);

        var registry = new LanguageRegistry(new[] { new LanguagePack(manifest.Id, folder, manifest.Contributes!) });
        Assert.Equal(manifest.Contributes!.Languages.Count, registry.Languages.Count);

        foreach (var language in registry.Languages.Where(l => l.ConfigurationPath is not null))
        {
            using var _ = JsonDocument.Parse(File.ReadAllText(language.ConfigurationPath!), JsoncOptions);
        }

        foreach (var grammar in manifest.Contributes.Grammars)
        {
            var path = registry.GrammarPath(grammar.ScopeName)!;
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(grammar.ScopeName, json.RootElement.GetProperty("scopeName").GetString());
        }

        foreach (var snippet in registry.Snippets)
        {
            using var _ = JsonDocument.Parse(File.ReadAllText(snippet.Path), JsoncOptions);
        }

        Assert.Equal(manifest.Contributes.LanguageServers.Count, registry.Servers.Count);
    }

    /// <summary>
    /// docs/SECURITY.md, S2 and S6: npm servers install exact versions (no "latest", no ranges), and no
    /// server is told to prefer something from the project (a TypeScript "fallbackPath" means the project's
    /// node_modules/typescript wins and runs).
    /// </summary>
    [Theory]
    [MemberData(nameof(PackFolders))]
    public void Servers_install_exact_versions_and_never_run_the_projects_copy(string folderName)
    {
        var folder = Path.Combine(RepoRoot(), "plugins", folderName);
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), ManifestOptions)!;
        foreach (var server in new LanguageRegistry(new[] { new LanguagePack(manifest.Id, folder, manifest.Contributes!) }).Servers)
        {
            foreach (var package in server.Npm?.Packages ?? [])
            {
                var at = package.LastIndexOf('@');
                var version = at > 0 ? package[(at + 1)..] : "";
                Assert.True(System.Text.RegularExpressions.Regex.IsMatch(version, @"^\d+\.\d+\.\d+([-+][0-9A-Za-z.-]+)?$"),
                    $"{folderName}/{server.Id}: npm package {package} has no exact version");
            }

            var options = server.InitializationOptions?.ToJsonString() ?? "";
            Assert.DoesNotContain("fallbackPath", options);
        }
    }

    [Fact]
    public void LangPython_Debugs_with_debugpy_from_its_own_tool()
    {
        var folder = Path.Combine(RepoRoot(), "plugins", "lang-python");
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), ManifestOptions)!;
        var registry = new LanguageRegistry(new[] { new LanguagePack(manifest.Id, folder, manifest.Contributes!) });

        var debugger = registry.DebuggerFor("python");
        Assert.NotNull(debugger);
        Assert.Equal("debugpy", debugger.Type);
        Assert.Equal(folder, debugger.PluginFolder);
        Assert.Equal("${toolDir:debugpy}", debugger.Env["pythonpath"]);
        Assert.Contains("debugpy", debugger.Tools);
        Assert.Contains(registry.Tools, t => t.Id == "debugpy" && t.Downloads.ContainsKey("win-x64") && t.Downloads.ContainsKey("win-arm64"));

        var configuration = debugger.FileConfiguration()!;
        Assert.Equal("launch", (string?)configuration["request"]);
        Assert.Equal("${file}", (string?)configuration["program"]);
        Assert.Equal("integratedTerminal", (string?)configuration["console"]);
    }

    [Fact]
    public void LangTypescript_Debugs_node_with_js_debug_as_a_server_on_the_ides_node()
    {
        var folder = Path.Combine(RepoRoot(), "plugins", "lang-typescript");
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), ManifestOptions)!;
        var registry = new LanguageRegistry(new[] { new LanguagePack(manifest.Id, folder, manifest.Contributes!) });

        var debugger = registry.DebuggerFor("javascript");
        Assert.NotNull(debugger);
        Assert.Same(debugger, registry.DebuggerFor("typescript"));
        Assert.Equal("pwa-node", debugger.Type); // as in VS Code's launch.json
        Assert.True(debugger.IsOfType("node"));
        Assert.True(debugger.Server);
        Assert.Equal("${node}", debugger.Command);
        Assert.Contains("${port}", debugger.Args);
        Assert.Equal(["js-debug"], debugger.Tools);
        var configuration = debugger.FileConfiguration()!;
        Assert.Equal("${file}", (string?)configuration["program"]);
        Assert.Equal("integratedTerminal", (string?)configuration["console"]);

        var tool = registry.Tools.Single(t => t.Id == "js-debug");
        Assert.Equal("src/dapDebugServer.js", tool.Executable); // the archive's one top folder is not kept
        Assert.All(tool.Downloads.Values, d => Assert.Matches("^[0-9a-f]{64}$", d.Sha256));
    }

    [Fact]
    public void LangPhp_Debugs_with_php_debug_and_checks_for_xdebug_first()
    {
        var folder = Path.Combine(RepoRoot(), "plugins", "lang-php");
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), ManifestOptions)!;
        var registry = new LanguageRegistry(new[] { new LanguagePack(manifest.Id, folder, manifest.Contributes!) });

        var debugger = registry.DebuggerFor("php");
        Assert.NotNull(debugger);
        Assert.Equal("php", debugger.Type); // as in VS Code's launch.json
        Assert.Equal("${node}", debugger.Command);
        Assert.False(debugger.Server); // stdio
        Assert.Equal(["php-debug"], debugger.Tools);

        var configuration = debugger.FileConfiguration()!;
        Assert.Equal(0, (int)configuration["port"]!); // the adapter picks a port and puts it into ${port}
        Assert.Equal("client_port=${port}", (string?)configuration["env"]!["XDEBUG_CONFIG"]);
        var check = Assert.Single(debugger.Checks);
        Assert.True(check.AppliesTo(configuration));
        Assert.Equal("Xdebug", check.Expect);
        Assert.Contains(debugger.InitialConfigurations, c => (string?)c["name"] == "PHP: Listen for Xdebug" && !check.AppliesTo(c));

        var tool = registry.Tools.Single(t => t.Id == "php-debug");
        Assert.Equal("extension/out/phpDebug.js", tool.Executable); // a .vsix has several top entries: kept as they are
        Assert.EndsWith(".vsix", tool.Downloads["win-x64"].Url);
    }

    [Fact]
    public void LangPowershell_Debugs_with_the_language_servers_files_in_a_console_tab()
    {
        var folder = Path.Combine(RepoRoot(), "plugins", "lang-powershell");
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), ManifestOptions)!;
        var registry = new LanguageRegistry(new[] { new LanguagePack(manifest.Id, folder, manifest.Contributes!) });

        var debugger = registry.DebuggerFor("powershell");
        Assert.NotNull(debugger);
        Assert.Equal("PowerShell", debugger.Type); // as in VS Code's launch.json
        Assert.Empty(debugger.Tools); // PowerShell Editor Services is already there for the hints: nothing else to download
        Assert.Equal("powershell", debugger.LanguageServer);
        Assert.Contains(registry.Servers, s => s.Id == debugger.LanguageServer);
        Assert.Equal("${serverHost}", debugger.Command);
        Assert.True(debugger.Console); // the script's output and input are in the tab, the protocol goes over ${pipe}
        Assert.Contains("${pipe}", debugger.Args);
        Assert.Contains("-DebugServiceOnly", debugger.Args);
        Assert.DoesNotContain("-Stdio", debugger.Args);
        Assert.Equal("powerShell/sendKeyPress", debugger.ConsoleKeyEvent);

        var configuration = debugger.FileConfiguration()!;
        Assert.Equal("${file}", (string?)configuration["script"]);
    }

    [Fact]
    public void LangCpp_Debugs_with_lldb_dap_of_the_free_compiler_after_compiling_the_file()
    {
        var folder = Path.Combine(RepoRoot(), "plugins", "lang-cpp");
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), ManifestOptions)!;
        var registry = new LanguageRegistry(new[] { new LanguagePack(manifest.Id, folder, manifest.Contributes!) });

        var debugger = registry.DebuggerFor("cpp");
        Assert.NotNull(debugger);
        Assert.Same(debugger, registry.DebuggerFor("c"));
        Assert.Equal("lldb-dap", debugger.Type); // as in the lldb-dap extension's launch.json
        Assert.Equal(["llvm-mingw"], debugger.Tools); // lldb-dap comes with the compiler: nothing else to download
        Assert.StartsWith("${toolDir:llvm-mingw}/bin/lldb-dap", debugger.Command);
        Assert.Equal("clang++", debugger.Prepare.Single(s => s.AppliesTo("cpp")).Command);
        Assert.Equal("clang", debugger.Prepare.Single(s => s.AppliesTo("c")).Command);
        Assert.All(debugger.Prepare, s => Assert.Contains("-g", s.Args));
        Assert.EndsWith(".exe", debugger.PreparedProgram);
        Assert.Equal(["objc_catch", "objc_throw"], debugger.HiddenExceptionFilters); // lldb-dap offers them, C/C++ has no use for them
        var configuration = debugger.FileConfiguration()!;
        Assert.True(DebugPrepare.IsNeeded(configuration));
        Assert.Equal("integratedTerminal", (string?)configuration["console"]);
    }

    [Fact]
    public void LangCsharp_Debugs_with_netcoredbg_after_building_the_nearest_project()
    {
        var folder = Path.Combine(RepoRoot(), "plugins", "lang-csharp");
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), ManifestOptions)!;
        var registry = new LanguageRegistry(new[] { new LanguagePack(manifest.Id, folder, manifest.Contributes!) });

        var debugger = registry.DebuggerFor("csharp");
        Assert.NotNull(debugger);
        Assert.Equal("coreclr", debugger.Type); // as in VS Code's launch.json examples
        Assert.Contains("--interpreter=vscode", debugger.Args);
        Assert.Contains("netcoredbg", debugger.Tools);
        Assert.Equal(2, debugger.Prepare.Count); // a real build (its exit code counts), then the program's path
        Assert.DoesNotContain(debugger.Prepare[0].Args, a => a.StartsWith("-getProperty"));
        Assert.Contains(debugger.Prepare[1].Args, a => a == "-getProperty:TargetPath");
        Assert.True(DebugPrepare.IsNeeded(debugger.FileConfiguration()!));

        var tool = registry.Tools.Single(t => t.Id == "netcoredbg");
        Assert.Equal("netcoredbg.exe", tool.Executable); // the archive's one top folder is not kept
        Assert.Matches("^[0-9a-f]{64}$", tool.Downloads["win-x64"].Sha256);
    }

    [Fact]
    public void LangCpp_Clangd_UsesTheFreeCompilersOwnCopy_AndMsvcsEnvironment()
    {
        var folder = Path.Combine(RepoRoot(), "plugins", "lang-cpp");
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), ManifestOptions)!;
        var clangd = new LanguageRegistry(new[] { new LanguagePack(manifest.Id, folder, manifest.Contributes!) }).Servers.Single();

        Assert.Equal("bin/clangd.exe", clangd.Compilers["llvm-mingw"].Command);
        Assert.True(clangd.Compilers.ContainsKey("msvc"));
        // The compiler's own clangd must be where the free compiler's tool puts its programs.
        var tool = manifest.Contributes!.Tools.Single(t => t.Id == "llvm-mingw");
        Assert.Equal("bin/clangd.exe", tool.Executable.Replace("clang++", "clangd"));
    }

    [Fact]
    public void Bundles_NameRealPlugins_AndTheirOwnTools()
    {
        var plugins = Path.Combine(RepoRoot(), "plugins");
        var manifests = Directory.GetDirectories(plugins)
            .Where(d => File.Exists(Path.Combine(d, "plugin.json")))
            .Select(d => JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(d, "plugin.json")), ManifestOptions)!)
            .ToDictionary(m => m.Id);
        using var bundles = JsonDocument.Parse(File.ReadAllText(Path.Combine(plugins, "bundles.json")), JsoncOptions);

        Assert.NotEmpty(bundles.RootElement.EnumerateArray());
        foreach (var bundle in bundles.RootElement.EnumerateArray())
        {
            var id = bundle.GetProperty("id").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(bundle.GetProperty("name").GetString()), id);
            var members = bundle.GetProperty("plugins").EnumerateArray().Select(p => p.GetString()!).ToList();
            Assert.All(members, m => Assert.True(manifests.ContainsKey(m), $"{id}: no plugin {m}"));
            if (bundle.TryGetProperty("tools", out var tools))
            {
                var offered = members.SelectMany(m => manifests[m].Contributes?.Tools ?? new()).Select(t => t.Id).ToHashSet();
                Assert.All(tools.EnumerateArray(), t => Assert.True(offered.Contains(t.GetString()!), $"{id}: no plugin of the bundle has {t}"));
            }
        }
    }

    [Theory]
    [InlineData("pwa-chrome", "chrome", "chrome.exe")]
    [InlineData("pwa-msedge", "msedge", "msedge.exe")]
    public void LangTypescript_Debugs_pages_in_a_browser_with_its_own_profile(string type, string alias, string program)
    {
        var folder = Path.Combine(RepoRoot(), "plugins", "lang-typescript");
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), ManifestOptions)!;
        var registry = new LanguageRegistry(new[] { new LanguagePack(manifest.Id, folder, manifest.Contributes!) });

        var debugger = registry.DebuggerFor("html", path => path.EndsWith(program, StringComparison.OrdinalIgnoreCase))!;
        Assert.Equal(type, debugger.Type); // as in VS Code's launch.json
        Assert.Same(debugger, registry.DebuggerOfType(alias));
        Assert.True(debugger.Server);
        Assert.Equal(["js-debug"], debugger.Tools);
        Assert.Equal("${dataDir}", (string?)debugger.Defaults["userDataDir"]);
        Assert.Equal("${file}", (string?)debugger.FileConfiguration()!["file"]);
        Assert.Contains(debugger.InitialConfigurations, c => c.ContainsKey("url"));

        Assert.Equal("pwa-node", registry.DebuggerFor("javascript")!.Type); // F5 on a script still means Node.js
        Assert.True(registry.TakesBreakpoints("typescriptreact"));
        Assert.Null(registry.DebuggerFor("typescriptreact"));
    }
}
