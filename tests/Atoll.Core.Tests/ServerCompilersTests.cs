using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Atoll.Core.Languages;

namespace Atoll.Core.Tests;

public class ServerCompilersTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly string CompilerFolder = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "llvm-mingw"));

    private static ServerDefinition Clangd(string compilers) => JsonSerializer.Deserialize<ServerDefinition>($$"""
        {
          "id": "cpp", "languages": [ "c", "cpp" ],
          "archive": { "package": "clangd", "version": "1", "command": "bin/clangd.exe", "args": [ "--log=error" ],
                       "downloads": { "win-x64": { "url": "https://x", "sha256": "ab" } } },
          "compilers": {{compilers}}
        }
        """, JsonOptions)!;

    private static readonly ServerDefinition WithBoth = Clangd("""
        { "LLVM-MinGW": { "command": "bin/clangd.exe", "args": [ "--query-driver=${compilerDir}/bin/*" ] }, "msvc": {} }
        """);

    [Fact]
    public void Compilers_AreRead_FromPluginJson_CaseInsensitive()
    {
        Assert.True(WithBoth.UsesCompiler);
        Assert.True(WithBoth.Compilers.ContainsKey("llvm-mingw"));
        Assert.False(Clangd("{}").UsesCompiler);
    }

    [Fact]
    public void FreeCompiler_ItsOwnServer_WhenItHasOne()
    {
        var expected = Path.Combine(CompilerFolder, "bin", "clangd.exe");
        var launch = WithBoth.LaunchWith(new CompilerContext("llvm-mingw", CompilerFolder, null), p => p == expected);

        Assert.NotNull(launch);
        Assert.Equal(expected, launch.Program);
        Assert.Equal(new[] { $"--query-driver={CompilerFolder.Replace('\\', '/')}/bin/*" }, launch.Args);
        Assert.Null(launch.Environment);
    }

    [Fact]
    public void FreeCompiler_WithoutTheProgram_TheDownloadedServer()
    {
        var launch = WithBoth.LaunchWith(new CompilerContext("llvm-mingw", CompilerFolder, null), _ => false);

        Assert.NotNull(launch);
        Assert.Null(launch.Program); // the downloaded clangd, still with the compiler's arguments
        Assert.Single(launch.Args);
    }

    [Fact]
    public void Msvc_TheDownloadedServer_InTheCompilersEnvironment()
    {
        var environment = new Dictionary<string, string> { ["INCLUDE"] = @"C:\VC\include" };
        var launch = WithBoth.LaunchWith(new CompilerContext("msvc", null, environment), _ => true);

        Assert.NotNull(launch);
        Assert.Null(launch.Program);
        Assert.Empty(launch.Args);
        Assert.Same(environment, launch.Environment);
    }

    [Fact]
    public void UnlistedCompiler_OrNone_StartsAsUsual()
    {
        var onlyMsvc = Clangd("""{ "msvc": {} }""");

        Assert.Null(onlyMsvc.LaunchWith(new CompilerContext("llvm-mingw", CompilerFolder, null), _ => true));
        Assert.Null(WithBoth.LaunchWith(null, _ => true));
    }

    [Theory]
    [InlineData("../evil.exe")]
    [InlineData("bin/../../evil.exe")]
    [InlineData(@"C:\Windows\evil.exe")]
    public void Command_StaysInsideTheCompilersFolder(string command)
    {
        var definition = Clangd($$"""{ "llvm-mingw": { "command": {{JsonSerializer.Serialize(command)}} } }""");
        var launch = definition.LaunchWith(new CompilerContext("llvm-mingw", CompilerFolder, null), _ => true);

        Assert.NotNull(launch);
        Assert.Null(launch.Program);
    }

    [Fact]
    public void SameAs_ComparesCompilerAndFolder()
    {
        var a = new CompilerContext("llvm-mingw", @"C:\Tools\llvm-mingw@1", null);

        Assert.True(a.SameAs(new CompilerContext("LLVM-MINGW", @"c:\tools\llvm-mingw@1", new Dictionary<string, string>())));
        Assert.False(a.SameAs(new CompilerContext("llvm-mingw", @"C:\Tools\llvm-mingw@2", null)));
        Assert.False(a.SameAs(new CompilerContext("msvc", null, null)));
        Assert.False(a.SameAs(null));
    }
}
