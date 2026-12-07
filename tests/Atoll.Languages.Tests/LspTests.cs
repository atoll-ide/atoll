using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Atoll.Core.Editing;
using Atoll.Sdk;
using Atoll.Core.Languages;
using Atoll.Languages.Lsp;
using Xunit;

namespace Atoll.Languages.Tests;

public class LspMappingTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void Completions_FromList_WithTextEdit_Snippet_AndKinds()
    {
        var result = Json("""
        {
          "isIncomplete": false,
          "items": [
            { "label": "log", "kind": 2, "detail": "(method) Console.log(...data: any[]): void\nmore",
              "sortText": "11", "textEdit": { "range": { "start": { "line": 3, "character": 8 }, "end": { "line": 3, "character": 10 } }, "newText": "log" } },
            { "label": "forEach", "kind": 2, "insertText": "forEach(${1:callback})", "insertTextFormat": 2 },
            { "label": "Array", "kind": 7, "labelDetails": { "description": "lib.es5" } },
            { "kind": 6 }
          ]
        }
        """);

        var items = LspMapping.ToCompletions(result);

        Assert.Equal(3, items.Count);
        Assert.Equal(CodeCompletionKind.Method, items[0].Item.Kind);
        Assert.Equal("(method) Console.log(...data: any[]): void", items[0].Item.Detail);
        Assert.Equal("11", items[0].Item.SortText);
        Assert.Equal((3, 8), (items[0].EditStartLine, items[0].EditStartCharacter));
        Assert.True(items[1].Item.IsSnippet);
        Assert.Equal("forEach(${1:callback})", items[1].Item.InsertText);
        Assert.Equal(CodeCompletionKind.Class, items[2].Item.Kind);
        Assert.Equal("lib.es5", items[2].Item.Detail);
        Assert.Equal("Array", items[2].Item.InsertText);
    }

    [Fact]
    public void Completions_FromPlainArray()
    {
        Assert.Single(LspMapping.ToCompletions(Json("""[ { "label": "x" } ]""")));
    }

    [Fact]
    public void Diagnostics_SeverityAndCode()
    {
        var list = LspMapping.ToDiagnostics(Json("""
        [ { "range": { "start": { "line": 1, "character": 2 }, "end": { "line": 1, "character": 5 } },
            "severity": 2, "code": 6133, "message": "'x' is declared but never used." },
          { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 1 } }, "message": "boom", "code": "E1" } ]
        """));

        Assert.Equal(new LspDiagnostic(1, 2, 1, 5, DiagnosticSeverity.Warning, "'x' is declared but never used.", "6133"), list[0] with { Raw = default });
        Assert.Equal(System.Text.Json.JsonValueKind.Object, list[0].Raw.ValueKind);
        Assert.Equal(DiagnosticSeverity.Error, list[1].Severity);
        Assert.Equal("E1", list[1].Code);
    }

    [Fact]
    public void Uri_RoundTrip_WithSpacesAndCyrillic_AndEncodedColon()
    {
        var path = OperatingSystem.IsWindows() ? @"C:\Проекты\my app\index.ts" : "/tmp/Проекты/my app/index.ts";
        Assert.Equal(path, LspMapping.UriToPath(LspMapping.PathToUri(path)));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(@"d:\x\a.ts", LspMapping.UriToPath("file:///d%3A/x/a.ts"));
        }
    }
}

public sealed class ServerFilesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-servers-{Guid.NewGuid():N}");

    public ServerFilesTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Definition_WithComments_AndServerDirInOptions()
    {
        File.WriteAllText(Path.Combine(_dir, "ts.json"), """
        {
          // comment
          "id": "typescript", "languages": ["typescript"],
          "npm": { "packages": ["a", "b"], "binPackage": "a", "args": ["--stdio"] },
          "initializationOptions": { "tsserver": { "fallbackPath": "${serverDir}/node_modules/typescript/lib" } },
        }
        """);
        File.WriteAllText(Path.Combine(_dir, "broken.json"), "{ nope");

        var definition = Assert.Single(ServerDefinition.LoadAll(_dir));
        Assert.Equal("typescript", definition.Name);
        var options = definition.InitializationOptionsFor(@"C:\s\typescript", @"C:\p")!.ToJsonString();
        Assert.Contains("C:/s/typescript/node_modules/typescript/lib", options);
    }

    [Theory]
    [InlineData("\"lib/cli.mjs\"")]
    [InlineData("{ \"typescript-language-server\": \"lib/cli.mjs\", \"other\": \"x.js\" }")]
    public void ResolveBin_StringOrObject(string bin)
    {
        var package = Path.Combine(_dir, "typescript-language-server");
        Directory.CreateDirectory(Path.Combine(package, "lib"));
        File.WriteAllText(Path.Combine(package, "lib", "cli.mjs"), "");
        File.WriteAllText(Path.Combine(package, "package.json"), $"{{ \"name\": \"typescript-language-server\", \"bin\": {bin} }}");

        Assert.Equal(Path.Combine(package, "lib", "cli.mjs"), ServerInstaller.ResolveBin(package, "typescript-language-server", null));
    }
}
