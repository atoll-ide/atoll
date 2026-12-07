using System.Text.Json;
using Atoll.Core.Editing;
using Atoll.Languages.Lsp;

namespace Atoll.Languages.Tests;

public class LspFeatureMappingTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static readonly string FileA = Path.Combine(Path.GetTempPath(), "a.ts");
    private static readonly string FileB = Path.Combine(Path.GetTempPath(), "b.ts");
    private static string Uri(string path) => new Uri(path).AbsoluteUri;

    [Fact]
    public void Workspace_edit_from_changes()
    {
        var edit = LspFeatureMapping.ToWorkspaceEdit(Json($$"""
            { "changes": { "{{Uri(FileA)}}": [ { "range": { "start": { "line": 1, "character": 2 }, "end": { "line": 1, "character": 5 } }, "newText": "abc" } ] } }
            """));

        var e = Assert.Single(edit.Edits);
        Assert.Equal(new FileTextEdit(FileA, 1, 2, 1, 5, "abc"), e);
    }

    [Fact]
    public void Workspace_edit_from_document_changes_skips_file_operations()
    {
        var edit = LspFeatureMapping.ToWorkspaceEdit(Json($$"""
            { "documentChanges": [
                { "textDocument": { "uri": "{{Uri(FileA)}}", "version": 3 }, "edits": [
                    { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 1 } }, "newText": "x" } ] },
                { "kind": "rename", "oldUri": "{{Uri(FileA)}}", "newUri": "{{Uri(FileB)}}" },
                { "textDocument": { "uri": "{{Uri(FileB)}}" }, "edits": [
                    { "range": { "start": { "line": 2, "character": 0 }, "end": { "line": 2, "character": 0 } }, "newText": "y", "annotationId": "a" } ] }
            ] }
            """));

        Assert.Equal(2, edit.Edits.Count);
        Assert.Equal(new[] { FileA, FileB }, edit.Files);
    }

    [Theory]
    [InlineData("""{ "start": { "line": 1, "character": 4 }, "end": { "line": 1, "character": 7 } }""", true, null)]
    [InlineData("""{ "range": { "start": { "line": 1, "character": 4 }, "end": { "line": 1, "character": 7 } }, "placeholder": "foo" }""", true, "foo")]
    [InlineData("""{ "defaultBehavior": true }""", false, null)]
    public void Prepare_rename_results(string json, bool hasRange, string? placeholder)
    {
        var target = LspFeatureMapping.ToRenameTarget(Json(json));

        Assert.NotNull(target);
        Assert.Equal(hasRange, target!.Range is not null);
        Assert.Equal(placeholder, target.Placeholder);
        if (hasRange)
        {
            Assert.Equal(new LspRange(1, 4, 1, 7), target.Range);
        }
    }

    [Fact]
    public void Prepare_rename_null_means_nothing_to_rename()
    {
        Assert.Null(LspFeatureMapping.ToRenameTarget(Json("null")));
    }

    [Fact]
    public void Hierarchical_document_symbols()
    {
        var symbols = LspFeatureMapping.ToDocumentSymbols(Json("""
            [ { "name": "Shape", "kind": 5, "detail": "class",
                "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 9, "character": 1 } },
                "selectionRange": { "start": { "line": 0, "character": 6 }, "end": { "line": 0, "character": 11 } },
                "children": [ { "name": "area", "kind": 6,
                    "range": { "start": { "line": 2, "character": 2 }, "end": { "line": 4, "character": 3 } },
                    "selectionRange": { "start": { "line": 2, "character": 2 }, "end": { "line": 2, "character": 6 } } } ] } ]
            """));

        var shape = Assert.Single(symbols);
        Assert.Equal(("Shape", SymbolKind.Class, 0, 6), (shape.Name, shape.Kind, shape.NameLine, shape.NameCharacter));
        Assert.Equal(("area", SymbolKind.Method), (shape.Children[0].Name, shape.Children[0].Kind));
    }

    [Fact]
    public void Flat_symbol_information_is_nested()
    {
        var symbols = LspFeatureMapping.ToDocumentSymbols(Json($$"""
            [ { "name": "area", "kind": 6, "containerName": "Shape", "location": { "uri": "{{Uri(FileA)}}",
                  "range": { "start": { "line": 2, "character": 2 }, "end": { "line": 4, "character": 3 } } } },
              { "name": "Shape", "kind": 5, "location": { "uri": "{{Uri(FileA)}}",
                  "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 9, "character": 1 } } } } ]
            """));

        var shape = Assert.Single(symbols);
        Assert.Equal("Shape", shape.Name);
        Assert.Equal("area", Assert.Single(shape.Children).Name);
    }

    [Fact]
    public void Workspace_symbols_with_and_without_range()
    {
        var symbols = LspFeatureMapping.ToWorkspaceSymbols(Json($$"""
            [ { "name": "Shape", "kind": 5, "containerName": "geo", "location": { "uri": "{{Uri(FileA)}}",
                  "range": { "start": { "line": 3, "character": 13 }, "end": { "line": 3, "character": 18 } } } },
              { "name": "area", "kind": 12, "location": { "uri": "{{Uri(FileB)}}" } },
              { "name": "remote", "kind": 12, "location": { "uri": "untitled:1" } } ]
            """));

        Assert.Equal(2, symbols.Count);
        Assert.Equal(new WorkspaceSymbolInfo("Shape", "geo", SymbolKind.Class, FileA, 3, 13), symbols[0]);
        Assert.Equal((FileB, 0, 0), (symbols[1].FilePath, symbols[1].Line, symbols[1].Character));
    }

    [Fact]
    public void Code_actions_and_commands()
    {
        var actions = LspFeatureMapping.ToCodeActions(Json("""
            [ { "title": "Add import", "kind": "quickfix", "isPreferred": true, "edit": { "changes": { } } },
              { "title": "Organize imports", "command": "_typescript.organizeImports", "arguments": [ "x" ] },
              { "title": "Extract", "kind": "refactor.extract", "disabled": { "reason": "Select an expression" } },
              { "title": "Resolve me", "kind": "quickfix", "data": { "id": 1 } },
              { "kind": "quickfix" } ]
            """));

        Assert.Equal(4, actions.Count);
        Assert.True(actions[0].IsPreferred);
        Assert.True(actions[0].HasEdit);
        Assert.Equal("_typescript.organizeImports", actions[1].Command!.Value.GetProperty("command").GetString());
        Assert.Equal("Select an expression", actions[2].Disabled);
        Assert.False(actions[3].HasEdit);
        Assert.Null(actions[3].Command);
    }

    [Fact]
    public void Code_action_with_a_command_object()
    {
        var action = Assert.Single(LspFeatureMapping.ToCodeActions(Json("""
            [ { "title": "Fix all", "kind": "source.fixAll", "command": { "title": "x", "command": "fix", "arguments": [ 1 ] } } ]
            """)));

        Assert.Equal("fix", action.Command!.Value.GetProperty("command").GetString());
    }

    [Fact]
    public void Folding_ranges_and_highlights()
    {
        var folds = LspFeatureMapping.ToFoldingRanges(Json("""
            [ { "startLine": 0, "endLine": 5, "kind": "region" }, { "startLine": 2, "endLine": 2 }, { "startLine": 3 } ]
            """));
        var highlights = LspFeatureMapping.ToHighlights(Json("""
            [ { "range": { "start": { "line": 0, "character": 4 }, "end": { "line": 0, "character": 5 } }, "kind": 3 },
              { "range": { "start": { "line": 2, "character": 0 }, "end": { "line": 2, "character": 1 } } } ]
            """));

        Assert.Equal(new[] { new FoldingRangeInfo(0, 5, "region") }, folds);
        Assert.Equal(new[] { true, false }, highlights.Select(h => h.IsWrite));
    }

    [Fact]
    public void Text_edits_of_formatting()
    {
        var edits = LspFeatureMapping.ToTextEdits(Json("""
            [ { "range": { "start": { "line": 0, "character": 6 }, "end": { "line": 0, "character": 6 } }, "newText": " " } ]
            """), FileA);

        Assert.Equal(new FileTextEdit(FileA, 0, 6, 0, 6, " "), Assert.Single(edits));
        Assert.Empty(LspFeatureMapping.ToTextEdits(Json("null"), FileA));
    }
}

public class DiagnosticsLimitTests
{
    [Fact]
    public void A_flood_of_diagnostics_is_cut_to_the_limit()
    {
        var item = """{ "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 1 } }, "message": "x" }""";
        var json = "[" + string.Join(",", Enumerable.Repeat(item, LspMapping.MaxDiagnostics + 500)) + "]";

        var list = LspMapping.ToDiagnostics(System.Text.Json.JsonDocument.Parse(json).RootElement);

        Assert.Equal(LspMapping.MaxDiagnostics, list.Count);
    }
}
