using System.Text.Json.Nodes;
using Atoll.Core.Debugging;
using Atoll.Core.Running;

namespace Atoll.Core.Tests;

public sealed class PackageScriptsTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "atoll-scripts-" + Guid.NewGuid().ToString("N"))).FullName;

    public PackageScriptsTests() => Directory.CreateDirectory(Path.Combine(_root, ".git")); // nothing above the test's folder counts

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private List<string> Names(string? root = null) => PackageScripts.Detect(root ?? _root).Select(c => c.Name).ToList();

    [Fact]
    public void Scripts_come_in_the_files_order_without_those_that_run_by_themselves()
    {
        Write("package.json", """{ "scripts": { "dev": "vite", "prebuild": "x", "build": "y", "postbuild": "z", "preview": "p", "post": "q", "-x": "bad", "n": 5 } }""");

        Assert.Equal(["npm: dev", "npm: build", "npm: preview", "npm: post"], Names());
        var dev = PackageScripts.Detect(_root)[0];
        Assert.Equal(("npm", _root), (dev.Command, dev.Cwd));
        Assert.Equal(["run", "dev"], dev.Args);
    }

    [Theory]
    [InlineData("pnpm-lock.yaml", null, "pnpm")]
    [InlineData("yarn.lock", null, "yarn")]
    [InlineData("bun.lock", null, "bun")]
    [InlineData("package-lock.json", null, "npm")]
    [InlineData(null, null, "npm")]
    [InlineData("package-lock.json", "pnpm@9.1.0+sha512.abc", "pnpm")] // what the project says outweighs a lock file
    [InlineData("yarn.lock", "evil & calc@1", "yarn")] // only known names become a command
    public void The_package_manager_is_the_projects(string? lockFile, string? named, string expected)
    {
        Write("package.json", new JsonObject { ["packageManager"] = named, ["scripts"] = new JsonObject { ["dev"] = "x" } }.ToJsonString());
        if (lockFile is not null)
        {
            Write(lockFile, "");
        }

        Assert.Equal([expected + ": dev"], Names());
    }

    [Theory]
    [InlineData("""["packages/*", "apps/**", "!apps/**/test"]""")]
    [InlineData("""{ "packages": ["./packages/*", "apps/**", "!apps/**/test"] }""")]
    public void Packages_of_a_monorepo_are_found_by_its_patterns(string workspaces)
    {
        Write("package.json", $$"""{ "workspaces": {{workspaces}}, "scripts": { "build": "x" } }""");
        AddPackages();

        Assert.Equal(["npm: build", "npm: dev (apps/admin/web)", "npm: dev (packages/ui)"], Names());
        var web = PackageScripts.Detect(_root)[1];
        Assert.Equal(Path.Combine(_root, "apps", "admin", "web"), web.Cwd);
        Assert.Equal((_root, "apps/admin/web"), (web.Script!.InstallFolder, web.Script.Package));
    }

    [Theory]
    [InlineData("# list\npackages:\n  - 'packages/*' # ours\n\n  - \"apps/**\"\n  - '!apps/**/test'\ncatalog:\n  - other/*\n")]
    [InlineData("packages: ['packages/*', \"apps/**\", '!apps/**/test']\n")]
    public void Packages_of_a_pnpm_monorepo_come_from_its_yaml(string yaml)
    {
        Write("package.json", """{ "workspaces": ["other/*"] }""");
        Write("pnpm-lock.yaml", "");
        Write("pnpm-workspace.yaml", yaml);
        AddPackages();

        Assert.Equal(["pnpm: dev (apps/admin/web)", "pnpm: dev (packages/ui)"], Names());
    }

    private void AddPackages()
    {
        foreach (var folder in new[] { "packages/ui", "packages/ui/node_modules/dep", "packages/deep/er", "apps/admin/web", "apps/admin/test", "apps/node_modules/dep", "other/x" })
        {
            Write(folder + "/package.json", """{ "scripts": { "dev": "x" } }""");
        }
    }

    [Fact]
    public void A_pattern_never_leads_out_of_the_project()
    {
        Write("outside/package.json", """{ "scripts": { "dev": "x" } }""");
        Write("project/package.json", """{ "workspaces": ["../outside", "../*", "C:/Windows"] }""");

        Assert.Empty(Names(Path.Combine(_root, "project")));
    }

    [Fact]
    public void A_package_opened_by_itself_takes_the_monorepos_manager_but_not_a_stray_lock_files()
    {
        Write("pnpm-lock.yaml", "");
        Write("packages/ui/package.json", """{ "scripts": { "dev": "x" }, "dependencies": { "a": "1" } }""");
        var ui = Path.Combine(_root, "packages", "ui");
        Assert.Equal(["npm: dev"], Names(ui)); // a forgotten lock file above

        Write("pnpm-workspace.yaml", "packages:\n  - packages/*\n");
        var script = PackageScripts.Detect(ui).Single().Script!;
        Assert.Equal(("pnpm", _root), (script.Manager, script.InstallFolder));
        Assert.True(PackageScripts.NeedsInstall(script));

        Directory.CreateDirectory(Path.Combine(_root, "node_modules"));
        Assert.False(PackageScripts.NeedsInstall(script));
    }

    [Fact]
    public void Dependencies_are_asked_for_only_when_there_are_some_and_none_is_installed()
    {
        Write("package.json", """{ "scripts": { "dev": "x" }, "devDependencies": {} }""");
        var script = PackageScripts.Detect(_root).Single().Script!;
        Assert.False(PackageScripts.NeedsInstall(script));

        Write("package.json", """{ "scripts": { "dev": "x" }, "devDependencies": { "vite": "7" } }""");
        Assert.True(PackageScripts.NeedsInstall(script));
        var step = PackageScripts.InstallPlan(script).Steps.Single();
        Assert.Equal(("npm", _root), (step.Program, step.WorkingDirectory));
        Assert.Equal(["install"], step.Arguments);

        Write(".pnp.cjs", "");
        Assert.False(PackageScripts.NeedsInstall(script));
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("[]")]
    [InlineData("""{ "scripts": [], "workspaces": 5 }""")]
    [InlineData("")]
    public void A_broken_file_gives_no_scripts(string text)
    {
        Write("package.json", text);
        Assert.Empty(Names());
    }

    [Fact]
    public void A_configuration_of_run_json_replaces_a_script_and_may_need_one_first()
    {
        Write("package.json", """{ "scripts": { "dev": "x", "build": "y" } }""");
        var user = new RunFile { Configurations = { new() { Name = "npm: dev", Command = "node" }, new() { Name = "Serve", Command = "node", Before = "npm: build" } } };
        var merged = RunPlanner.Merge(ProjectConfigurations.Detect(_root, null), user);

        Assert.Null(merged.Configurations.Single(c => c.Name == "npm: dev").Script);
        var plan = RunPlanner.ForConfiguration(merged, "Serve", new RunContext(null, _root));
        Assert.Equal(["npm: build", "Serve"], plan.Steps.Select(s => s.Title));
        Assert.Equal(RunCompiler.None, plan.Compiler);
    }

    [Fact]
    public void The_debugger_starts_the_package_manager_with_the_rest_as_for_a_file()
    {
        var debugger = new DebuggerContribution
        {
            Type = "pwa-node",
            InitialConfigurations = { new JsonObject { ["request"] = "launch", ["program"] = "${file}", ["cwd"] = "${fileDirname}", ["console"] = "integratedTerminal" } },
        };
        var script = new PackageScript("pnpm", "dev", _root, null, _root);

        var made = DebugLaunch.Expand(DebugLaunch.ScriptConfiguration(debugger, script, @"C:\tools\pnpm.cmd"), new RunContext(null, _root)); // no file is open

        Assert.False(made.ContainsKey("program"));
        Assert.Equal("""["run","dev"]""", made["runtimeArgs"]!.ToJsonString());
        Assert.Equal((@"C:\tools\pnpm.cmd", _root, "integratedTerminal"), ((string)made["runtimeExecutable"]!, (string)made["cwd"]!, (string)made["console"]!));
        Assert.Equal(_root.Replace('\\', '/') + "/**", (string)made["resolveSourceMapLocations"]![0]!);
        Assert.True(debugger.InitialConfigurations[0].ContainsKey("program"));
    }
}
