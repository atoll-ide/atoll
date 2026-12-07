using AgentsPlugin.Setup;
using Atoll.Core.Security;
using Atoll.Languages.Lsp;

namespace AgentsPlugin.Tests;

public sealed class ClaudeSetupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-claude-setup-" + Guid.NewGuid().ToString("N"));
    private readonly ServerInstaller _installer;
    private readonly MemorySecretStore _secrets = new();
    private string? _claudeCode;
    private Version? _version = new(2, 1, 333);
    private int _installOffers;
    private int _versionReads;

    public ClaudeSetupTests() =>
        _installer = new ServerInstaller(Path.Combine(_root, "plugins"), Path.Combine(_root, "packages"), new NodeRuntime(Path.Combine(_root, "node")));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private ClaudeSetup Setup() => new(_installer, _secrets, Path.Combine(_root, "claude-config"), () => _claudeCode,
        _ =>
        {
            _versionReads++;
            return _version;
        },
        () => _installOffers++);

    private static void Write(string path, string text = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void InstallClaudeCode()
    {
        _claudeCode = Path.Combine(_root, "home", ".local", "bin", "claude.exe");
        Write(_claudeCode);
    }

    private void InstallNodeAndAdapter()
    {
        Write(Path.Combine(_root, "node", "v24.11.1", "node.exe"));
        Write(Path.Combine(_root, "node", "v24.11.1", "node_modules", "npm", "bin", "npm-cli.js"));
        var definition = ClaudeSetup.Adapter;
        var folder = _installer.FolderOf(definition);
        var package = Path.Combine(folder, "node_modules", definition.Npm!.BinPackage);
        Write(Path.Combine(package, "package.json"), """{ "bin": { "claude-agent-acp": "dist/index.js" } }""");
        Write(Path.Combine(package, "dist", "index.js"));
        Write(Path.Combine(folder, "ide-packages.txt"), definition.PackageList);
        Write(Path.Combine(folder, ".users", $"{definition.PluginId}+{definition.Id}"));
    }

    [Fact]
    public void Claude_is_only_on_an_api_key_never_with_the_agents_own_sign_in()
    {
        var setup = Setup();
        Assert.False(setup.SignsInWithAgent);
        Assert.False(setup.HasPlanLimits);
    }

    [Fact]
    public async Task Without_claude_code_it_offers_anthropics_installer_and_downloads_nothing()
    {
        var info = Setup().Inspect();
        Assert.False(info.IsReady);
        Assert.Equal("Установить Claude Code", info.Button);

        var message = await Setup().InstallAsync(null, CancellationToken.None);
        Assert.Equal(1, _installOffers);
        Assert.Contains("Повторить", message);
        Assert.False(_installer.Node.IsInstalled);
    }

    [Fact]
    public void An_old_claude_code_must_be_updated_first()
    {
        InstallClaudeCode();
        _version = new Version(2, 1, 300);
        var info = Setup().Inspect();
        Assert.Equal("Обновите Claude Code", info.Title);
        Assert.Null(info.Button);
        Assert.Contains("2.1.328", info.Text);
    }

    [Fact]
    public void The_version_is_read_once_per_program_file()
    {
        InstallClaudeCode();
        var setup = Setup();
        setup.Inspect();
        setup.Inspect();
        Assert.Equal(1, _versionReads);
    }

    [Fact]
    public void Missing_adapter_names_the_sdk_license()
    {
        InstallClaudeCode();
        var info = Setup().Inspect();
        Assert.Equal("Установить", info.Button);
        Assert.Contains("Claude Agent SDK", info.Text);
        Assert.Contains("legal-and-compliance", info.Text);
        Assert.True(ClaudeSetup.Adapter.Npm!.OmitOptional); // no 416 MB Claude Code copy from npm
        Assert.Equal("@agentclientprotocol/claude-agent-acp@0.115.0 --omit=optional", ClaudeSetup.Adapter.PackageList);
    }

    [Fact]
    public void Everything_installed_but_no_key_asks_for_the_key_then_is_ready()
    {
        InstallClaudeCode();
        InstallNodeAndAdapter();
        var setup = Setup();
        Assert.True(setup.Inspect().NeedsApiKey);
        Assert.Equal("нет ключа API Anthropic", setup.Launch().Problem);

        setup.SetApiKey("  sk-ant-test  ");
        Assert.True(setup.Inspect().IsReady);
        Assert.Equal("sk-ant-test", _secrets.Get(ClaudeSetup.ApiKeySecret));

        setup.DeleteApiKey();
        Assert.False(setup.HasApiKey);
    }

    [Fact]
    public void Launch_passes_the_key_its_own_settings_folder_and_the_users_claude_code()
    {
        InstallClaudeCode();
        InstallNodeAndAdapter();
        var setup = Setup();
        setup.SetApiKey("sk-ant-test");

        var (launch, problem) = setup.Launch();
        Assert.Null(problem);
        Assert.Equal("sk-ant-test", launch!.Environment["ANTHROPIC_API_KEY"]);
        Assert.Equal(Path.Combine(_root, "claude-config"), launch.Environment["CLAUDE_CONFIG_DIR"]);
        Assert.True(Directory.Exists(Path.Combine(_root, "claude-config")));
        Assert.Equal(_claudeCode, launch.Environment["CLAUDE_CODE_EXECUTABLE"]);
        Assert.EndsWith("index.js", launch.Arguments.Last());
    }

    [Theory]
    [InlineData("2.1.333 (Claude Code)\n", "2.1.333")]
    [InlineData("  2.1.328  ", "2.1.328")]
    [InlineData("claude: not found", null)]
    [InlineData("", null)]
    public void Version_output_is_parsed(string output, string? expected) =>
        Assert.Equal(expected is null ? null : Version.Parse(expected), ClaudeSetup.ParseVersion(output));
}
