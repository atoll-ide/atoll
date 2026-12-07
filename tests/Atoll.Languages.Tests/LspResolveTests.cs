using System.Text.Json;
using Atoll.Core.Editing;
using Atoll.Languages.Lsp;

namespace Atoll.Languages.Tests;

/// <summary>Completion details: documentation in the list, the raw item kept for completionItem/resolve, the resolve answer.</summary>
public class LspResolveTests
{
    [Fact]
    public void ListItem_KeepsDocumentation_Preselect_AndTheRawJson()
    {
        using var json = JsonDocument.Parse("""
            { "isIncomplete": false, "items": [
              { "label": "retryCount", "kind": 5, "preselect": true, "data": { "file": "a.ts", "pos": 7 },
                "documentation": { "kind": "markdown", "value": "How many **times**." } } ] }
            """);

        var completion = Assert.Single(LspMapping.ToCompletions(json.RootElement));

        Assert.Equal("How many **times**.", completion.Item.Documentation);
        Assert.True(completion.Item.Preselect);
        Assert.Equal(CodeCompletionKind.Field, completion.Item.Kind);
        Assert.Equal(7, completion.Raw.GetProperty("data").GetProperty("pos").GetInt32()); // sent back as is on resolve
    }

    [Fact]
    public void ResolveAnswer_GivesDetailAndDocumentation()
    {
        using var json = JsonDocument.Parse("""
            { "label": "retryCount", "detail": "(property) retryCount:\n    number", "documentation": "Plain text docs" }
            """);

        var (detail, documentation) = LspMapping.ToResolvedDetails(json.RootElement);

        Assert.Equal("(property) retryCount:\n    number", detail); // whole, for the details island
        Assert.Equal("(property) retryCount:", LspMapping.FirstLine(detail!)); // the row
        Assert.Equal("Plain text docs", documentation);
    }

    [Fact]
    public void AutoImport_InTheListOrOnResolve_AndCommitCharacters()
    {
        using var list = JsonDocument.Parse("""
            [ { "label": "readFile", "commitCharacters": [".", ",", "(", "too long"],
                "additionalTextEdits": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 0 } },
                                           "newText": "import { readFile } from 'fs';\n" } ] } ]
            """);
        var item = Assert.Single(LspMapping.ToCompletions(list.RootElement)).Item;
        Assert.Equal(".,(", item.CommitCharacters);
        Assert.Equal(new CompletionTextEdit(0, 0, 0, 0, "import { readFile } from 'fs';\n"), Assert.Single(item.AdditionalEdits!));

        using var resolved = JsonDocument.Parse("""
            { "label": "Shape", "detail": "class Shape",
              "additionalTextEdits": [ { "range": { "start": { "line": 2, "character": 0 }, "end": { "line": 2, "character": 0 } },
                                         "newText": "import { Shape } from './shape';\n" } ] }
            """);
        var answer = LspMapping.ToResolved(resolved.RootElement);
        Assert.Equal("class Shape", answer.Detail);
        Assert.Equal(2, Assert.Single(answer.AdditionalEdits!).StartLine);

        using var none = JsonDocument.Parse("""{ "label": "x", "additionalTextEdits": [] }""");
        Assert.Null(LspMapping.ToResolved(none.RootElement).AdditionalEdits);
        Assert.Null(LspMapping.CommitCharacters(none.RootElement, "commitCharacters"));
    }

    [Fact]
    public void ResolveAnswer_WithoutDetails_ChangesNothing()
    {
        using var json = JsonDocument.Parse("""{ "label": "x" }""");
        Assert.Equal((null, null), LspMapping.ToResolvedDetails(json.RootElement));
        Assert.Equal((null, null), LspMapping.ToResolvedDetails(default));
    }
}
