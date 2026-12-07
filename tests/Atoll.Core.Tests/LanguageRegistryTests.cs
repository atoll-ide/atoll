using System.IO;
using System.Text.Json;
using Atoll.Core.Languages;

namespace Atoll.Core.Tests;

public class LanguageRegistryTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly string Folder = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "lang-pack"));

    private static LanguagePack Pack(string id, string contributesJson) =>
        new(id, Folder, JsonSerializer.Deserialize<PluginContributions>(contributesJson, JsonOptions)!);

    private static readonly LanguagePack TypeScript = Pack("lang-typescript", """
        {
          "languages": [
            { "id": "typescript", "aliases": [ "TypeScript", "ts" ], "extensions": [ ".ts", ".mts" ], "configuration": "ts.json" },
            { "id": "javascript", "extensions": [ ".js" ], "filenames": [ "jakefile" ] }
          ],
          "grammars": [
            { "language": "typescript", "scopeName": "source.ts", "path": "syntaxes/TypeScript.tmLanguage.json" }
          ],
          "snippets": [ { "language": "typescript", "path": "snippets/typescript.json" } ],
          "languageServers": [
            // comments are allowed, as in the rest of plugin.json
            { "id": "typescript", "languages": [ "typescript", "javascript" ],
              "npm": { "packages": [ "typescript-language-server" ], "binPackage": "typescript-language-server" } }
          ]
        }
        """);

    [Fact]
    public void File_IsFound_ByExtension_CaseInsensitive_AndByWholeName()
    {
        var registry = new LanguageRegistry(new[] { TypeScript });

        var ts = registry.FindByPath(@"C:\p\src\App.TS");
        Assert.NotNull(ts);
        Assert.Equal("typescript", ts!.Id);
        Assert.Equal("TypeScript", ts.Name);
        Assert.Equal("source.ts", ts.GrammarScope);
        Assert.Equal("lang-typescript", ts.PluginId);
        Assert.Equal(Path.Combine(Folder, "ts.json"), ts.ConfigurationPath);

        Assert.Equal("javascript", registry.FindByPath(@"C:\p\Jakefile")?.Id);
        Assert.Null(registry.FindByPath(@"C:\p\main.py"));
    }

    [Fact]
    public void Language_WithoutGrammar_HasNoScope_AndIdAsName()
    {
        var registry = new LanguageRegistry(new[] { TypeScript });

        var js = registry.FindById("javascript")!;
        Assert.Null(js.GrammarScope);
        Assert.Equal("javascript", js.Name);
    }

    [Fact]
    public void LanguageId_FallsBackToBuiltInTable()
    {
        var registry = new LanguageRegistry(new[] { TypeScript });

        Assert.Equal("typescript", registry.LanguageIdFor("a.mts"));
        Assert.Equal("python", registry.LanguageIdFor("a.py"));
        Assert.Equal("plaintext", LanguageRegistry.Empty.LanguageIdFor("a.unknown"));
    }

    [Fact]
    public void Paths_AreResolved_AgainstThePluginFolder()
    {
        var registry = new LanguageRegistry(new[] { TypeScript });

        Assert.Equal(Path.Combine(Folder, "syntaxes", "TypeScript.tmLanguage.json"), registry.GrammarPath("source.ts"));
        Assert.Null(registry.GrammarPath("source.js"));
        var snippet = Assert.Single(registry.Snippets);
        Assert.Equal("typescript", snippet.Language);
        Assert.Equal(Path.Combine(Folder, "snippets", "typescript.json"), snippet.Path);
    }

    [Fact]
    public void Server_GetsItsIdAsName_WhenNameIsMissing()
    {
        var registry = new LanguageRegistry(new[] { TypeScript });

        var server = Assert.Single(registry.Servers);
        Assert.Equal("typescript", server.Name);
        Assert.Equal(new[] { "typescript-language-server" }, server.Npm!.Packages);
    }

    [Fact]
    public void FirstPlugin_Wins_OnConflicts_AndLongerExtensionWins()
    {
        var other = Pack("lang-other", """
            {
              "languages": [
                { "id": "typescript", "aliases": [ "Other TS" ], "extensions": [ ".ts" ] },
                { "id": "ts-declarations", "extensions": [ ".d.ts" ] }
              ],
              "grammars": [ { "language": "typescript", "scopeName": "source.ts", "path": "other.json" } ],
              "languageServers": [ { "id": "typescript", "languages": [ "typescript" ], "npm": { "binPackage": "x" } } ]
            }
            """);
        var registry = new LanguageRegistry(new[] { TypeScript, other });

        Assert.Equal("TypeScript", registry.FindByPath("a.ts")!.Name);
        Assert.Equal("ts-declarations", registry.FindByPath("lib.d.ts")!.Id);
        Assert.EndsWith("TypeScript.tmLanguage.json", registry.GrammarPath("source.ts"));
        Assert.Single(registry.Servers);
    }

    [Fact]
    public void Server_WithoutNpm_IsSkipped()
    {
        var pack = Pack("x", """{ "languageServers": [ { "id": "broken", "languages": [ "x" ] } ] }""");

        Assert.Empty(new LanguageRegistry(new[] { pack }).Servers);
    }
}
