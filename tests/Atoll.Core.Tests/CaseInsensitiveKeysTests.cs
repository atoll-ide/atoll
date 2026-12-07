using System.Text.Json;
using Atoll.Core.Languages;
using Atoll.Core.Running;
using Atoll.Core.Toolchain;

namespace Atoll.Core.Tests;

/// <summary>
/// Keys of plugin.json and run.json dictionaries are case-insensitive after reading too: without
/// Populate, System.Text.Json replaces the case-insensitive dictionary with its own ordinal one.
/// </summary>
public class CaseInsensitiveKeysTests
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public void RunConfiguration_Env_And_RunnerCompilers()
    {
        var run = JsonSerializer.Deserialize<RunConfiguration>("""{ "name": "a", "command": "x", "env": { "Path": "p" } }""", Options)!;
        var runner = JsonSerializer.Deserialize<RunnerContribution>("""{ "language": "cpp", "compilers": { "MSVC": { "command": "cl" } } }""", Options)!;

        Assert.Equal("p", run.Env["PATH"]);
        Assert.True(runner.Compilers.ContainsKey("msvc"));
    }

    [Fact]
    public void Tool_And_Server_Downloads()
    {
        var tool = JsonSerializer.Deserialize<ToolDefinition>("""{ "id": "t", "downloads": { "WIN-X64": { "url": "u" } }, "env": { "Dotnet_Root": "d" } }""", Options)!;
        var server = JsonSerializer.Deserialize<ArchiveServer>("""{ "package": "p", "downloads": { "Win-X64": { "url": "u" } } }""", Options)!;

        Assert.True(tool.Downloads.ContainsKey("win-x64"));
        Assert.True(tool.Env.ContainsKey("DOTNET_ROOT"));
        Assert.True(server.Downloads.ContainsKey("win-x64"));
    }
}
