using AgentsPlugin.Registry;

namespace AgentsPlugin.Tests;

/// <summary>The ACP registry: reading it, what can be installed here, keeping the added agents, finding the program.</summary>
public sealed class RegistryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-registry-{Guid.NewGuid():N}");

    public RegistryTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Entries as cdn.agentclientprotocol.com/registry/v1/latest/registry.json had them on 11.12.2026 (shortened).</summary>
    private const string Json = """
        {"version":"1.0.0","agents":[
          {"id":"gemini","name":"Gemini CLI","version":"0.73.0","description":"Google's official CLI for Gemini","authors":["Google"],"license":"Apache-2.0",
           "repository":"https://github.com/google-gemini/gemini-cli","distribution":{"npx":{"package":"@google/gemini-cli@0.73.0","args":["--acp"]}}},
          {"id":"grok-build","name":"Grok Build","version":"1.0.111","authors":["xAI"],"license":"proprietary",
           "distribution":{"npx":{"package":"@xai-official/grok@1.0.111","args":["agent","stdio"]}}},
          {"id":"goose","name":"goose","version":"1.63.0","authors":["Block"],"license":"Apache-2.0","distribution":{"binary":{
             "windows-x86_64":{"archive":"https://github.com/block/goose/releases/download/v1.63.0/goose-x86_64-pc-windows-msvc.zip","cmd":"./goose-package\\goose.exe","args":["acp"],"sha256":"abc123"},
             "darwin-aarch64":{"archive":"https://x/goose.tar.bz2","cmd":"./goose","args":["acp"],"sha256":"def"}}}},
          {"id":"stakpak","name":"Stakpak","version":"1.0","authors":["Stakpak"],"license":"Apache-2.0","distribution":{"binary":{
             "windows-x86_64":{"archive":"https://x/stakpak.zip","cmd":"./stakpak.exe","args":["acp"]}}}},
          {"id":"minion-code","name":"Minion Code","version":"0.1.44","license":"AGPL-3.0","distribution":{"uvx":{"package":"minion-code@0.1.44","args":["acp"]}}},
          {"id":"mac-only","name":"Mac Only","version":"1","distribution":{"binary":{"darwin-aarch64":{"archive":"https://x/a.zip","cmd":"./a","sha256":"1"}}}},
          {"name":"no id","distribution":{}},
          {"id":"codex-acp","name":"Codex","version":"2.13.0","distribution":{"npx":{"package":"@agentclientprotocol/codex-acp@2.13.0"}}}
        ]}
        """;

    [Fact]
    public void Registry_entries_for_this_platform_and_what_can_be_installed()
    {
        var agents = AcpRegistry.Parse(Json, "windows-x86_64").ToDictionary(a => a.Id);

        Assert.Equal(7, agents.Count); // the one without an id is left out
        var gemini = agents["gemini"];
        Assert.Equal("@google/gemini-cli", gemini.Npx!.Name);
        Assert.Equal(["--acp"], gemini.Npx.Args);
        Assert.Equal(["Google"], gemini.Authors);
        Assert.Equal("https://github.com/google-gemini/gemini-cli", gemini.Website);
        Assert.Null(gemini.CannotInstall);
        Assert.Equal("@xai-official/grok", agents["grok-build"].Npx!.Name);

        var goose = agents["goose"];
        Assert.Equal("./goose-package\\goose.exe", goose.Binary!.Cmd);
        Assert.Equal("abc123", goose.Binary.Sha256);
        Assert.Null(goose.CannotInstall);

        Assert.NotNull(agents["stakpak"].CannotInstall); // no checksum
        Assert.NotNull(agents["minion-code"].CannotInstall); // uv only
        Assert.True(agents["minion-code"].HasUvx);
        Assert.NotNull(agents["mac-only"].CannotInstall); // nothing for Windows
        Assert.Contains("codex-acp", AcpRegistry.BuiltIn);
    }

    [Fact]
    public void Authors_are_shown_without_mail_addresses()
    {
        Assert.Equal("Augment Code", AcpRegistry.Author("Augment Code <support@augmentcode.com>"));
        Assert.Equal("Google", AcpRegistry.Author("Google"));
        Assert.Equal("", AcpRegistry.Author("<only@mail.com>"));
    }

    [Fact]
    public void Added_agents_are_kept_as_they_were()
    {
        var file = Path.Combine(_dir, "data", "registry-agents.json");
        var agents = AcpRegistry.Parse(Json, "windows-x86_64").Where(a => a.Id is "gemini" or "goose").ToList();

        AcpRegistry.SaveAdded(file, agents);
        var back = AcpRegistry.LoadAdded(file);

        Assert.Equal(["gemini", "goose"], back.Select(a => a.Id));
        Assert.Equal("@google/gemini-cli@0.73.0", back[0].Npx!.Package);
        Assert.Equal("abc123", back[1].Binary!.Sha256);
        Assert.Null(back[1].CannotInstall);

        File.WriteAllText(file, "[ broken");
        Assert.Empty(AcpRegistry.LoadAdded(file));
    }

    [Fact]
    public void Installer_definitions_npm_at_the_exact_version_or_the_checked_archive()
    {
        var agents = AcpRegistry.Parse(Json, "windows-x86_64").ToDictionary(a => a.Id);

        var npm = RegistryAgentSetup.DefinitionOf(agents["gemini"]);
        Assert.Equal(["@google/gemini-cli@0.73.0"], npm.Npm!.Packages);
        Assert.Equal("@google/gemini-cli", npm.Npm.BinPackage);
        Assert.Null(npm.Archive);

        var archive = RegistryAgentSetup.DefinitionOf(agents["goose"]);
        Assert.Null(archive.Npm);
        var download = Assert.Single(archive.Archive!.Downloads).Value;
        Assert.Equal("abc123", download.Sha256);
        Assert.EndsWith("goose-x86_64-pc-windows-msvc.zip", download.Url);
    }

    [Fact]
    public void The_program_is_found_with_or_without_the_archives_top_folder()
    {
        var folder = Path.Combine(_dir, "goose");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "goose.exe"), ""); // the installer dropped "goose-package/"

        Assert.Equal(Path.Combine(folder, "goose.exe"), RegistryAgentSetup.ProgramIn(folder, "./goose-package\\goose.exe"));

        var nested = Path.Combine(_dir, "devin");
        Directory.CreateDirectory(Path.Combine(nested, "bin"));
        File.WriteAllText(Path.Combine(nested, "bin", "devin.exe"), "");
        Assert.Equal(Path.Combine(nested, "bin", "devin.exe"), RegistryAgentSetup.ProgramIn(nested, "./bin\\devin.exe"));

        var deep = Path.Combine(_dir, "cortex");
        Directory.CreateDirectory(Path.Combine(deep, "x", "y"));
        File.WriteAllText(Path.Combine(deep, "x", "y", "cortex.exe"), "");
        Assert.Equal(Path.Combine(deep, "x", "y", "cortex.exe"), RegistryAgentSetup.ProgramIn(deep, "./coco-1.0/cortex.exe")); // by name

        Assert.Null(RegistryAgentSetup.ProgramIn(deep, "../outside.exe"));
    }
}
