using System.Text.Json;
using Atoll.Languages.Lsp;
using Atoll.Sdk;

namespace Atoll.Languages.Tests;

/// <summary>Hover, signature help and definition results as servers send them.</summary>
public class LspNavigationTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void Hover_MarkupContent_WithRange()
    {
        var hover = LspMapping.ToHover(Json("""
            { "contents": { "kind": "markdown", "value": "```typescript\nconst x: number\n```" },
              "range": { "start": { "line": 2, "character": 6 }, "end": { "line": 2, "character": 7 } } }
            """))!;

        Assert.StartsWith("```typescript", hover.Markdown);
        Assert.Equal((2, 6, 2, 7), (hover.StartLine, hover.StartCharacter, hover.EndLine, hover.EndCharacter));
    }

    [Fact]
    public void Hover_MarkedStrings_BecomeMarkdown_EmptyIsNull()
    {
        var hover = LspMapping.ToHover(Json("""{ "contents": [ { "language": "php", "value": "function f()" }, "Docs **here**", "" ] }"""))!;

        Assert.Equal("```php\nfunction f()\n```\n\nDocs **here**", hover.Markdown);
        Assert.Null(hover.StartLine);
        Assert.Null(LspMapping.ToHover(Json("""{ "contents": "" }""")));
        Assert.Null(LspMapping.ToHover(Json("null")));
    }

    [Fact]
    public void SignatureHelp_StringLabels_AreFoundInOrder()
    {
        // Two parameters with the same text: the second must be found after the first.
        var help = LspMapping.ToSignatureHelp(Json("""
            { "signatures": [ { "label": "max(a: number, a: number): number", "documentation": { "kind": "markdown", "value": "Larger one" },
                                "parameters": [ { "label": "a: number" }, { "label": "a: number", "documentation": "second" } ] } ],
              "activeSignature": 0, "activeParameter": 1 }
            """))!;

        var signature = Assert.Single(help.Signatures);
        Assert.Equal("Larger one", signature.Documentation);
        Assert.Equal((4, 13), (signature.Parameters[0].Start, signature.Parameters[0].End));
        Assert.Equal((15, 24), (signature.Parameters[1].Start, signature.Parameters[1].End));
        Assert.Equal("second", signature.Parameters[1].Documentation);
        Assert.Equal(1, help.ActiveParameter);
    }

    [Fact]
    public void SignatureHelp_OffsetLabels_PerSignatureActiveParameter_AndEmpty()
    {
        var help = LspMapping.ToSignatureHelp(Json("""
            { "signatures": [ { "label": "f(x)", "parameters": [] },
                              { "label": "f(x, y)", "parameters": [ { "label": [2, 3] }, { "label": [5, 99] } ], "activeParameter": 1 } ],
              "activeSignature": 5 }
            """))!;

        Assert.Equal(1, help.ActiveSignature); // clamped to the list
        Assert.Equal(0, help.ActiveParameter);
        Assert.Equal(1, help.Signatures[1].ActiveParameter);
        Assert.Equal((5, 7), (help.Signatures[1].Parameters[1].Start, help.Signatures[1].Parameters[1].End)); // clamped to the label
        Assert.Null(LspMapping.ToSignatureHelp(Json("""{ "signatures": [] }""")));
        Assert.Null(LspMapping.ToSignatureHelp(Json("null")));
    }

    [Fact]
    public void Definitions_Location_Array_AndLinks()
    {
        var single = LspMapping.ToLocations(Json("""
            { "uri": "file:///d%3A/p/a.ts", "range": { "start": { "line": 1, "character": 2 }, "end": { "line": 1, "character": 5 } } }
            """));
        Assert.Equal(new SourceLocation(@"d:\p\a.ts", 1, 2, 1, 5), Assert.Single(single));

        var links = LspMapping.ToLocations(Json("""
            [ { "targetUri": "file:///c:/lib/x.d.ts",
                "targetRange": { "start": { "line": 10, "character": 0 }, "end": { "line": 20, "character": 1 } },
                "targetSelectionRange": { "start": { "line": 12, "character": 9 }, "end": { "line": 12, "character": 14 } } },
              { "uri": "untitled:Untitled-1", "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 1 } } } ]
            """));
        var link = Assert.Single(links); // non-file URIs are skipped
        Assert.Equal((12, 9, 12, 14), (link.StartLine, link.StartCharacter, link.EndLine, link.EndCharacter));
        Assert.Empty(LspMapping.ToLocations(Json("null")));
    }
}

public class CompletionSigilTests
{
    [Theory]
    [InlineData("  @", "@include", "include", "include")]
    [InlineData("  $", "$var", "var", "var")]
    [InlineData("  .", "@include", "@include", "@include")] // not after a sigil: unchanged
    [InlineData("  @", "mixin", "mixin", "mixin")]          // does not start with it: unchanged
    public void TypedSigil_IsNotInsertedTwice(string before, string label, string insert, string match)
    {
        var item = Atoll.Languages.Lsp.LanguageServerManager.WithoutTypedSigil(
            new Atoll.Core.Editing.CodeCompletionItem(label, label, Atoll.Core.Editing.CodeCompletionKind.Keyword), before);

        Assert.Equal(insert, item.InsertText);
        Assert.Equal(match, item.MatchText);
        Assert.Equal(label, item.Label);
    }

    [Fact]
    public void LspFilterText_IsKept_WhenItDiffersFromTheLabel()
    {
        var items = LspMapping.ToCompletions(JsonDocument.Parse("""
            [ { "label": "@media", "filterText": "@media" }, { "label": "Console", "filterText": "console" } ]
            """).RootElement);

        Assert.Null(items[0].Item.FilterText);
        Assert.Equal("console", items[1].Item.FilterText);
    }

    [Fact]
    public void CompletionDocumentation_StringOrMarkup()
    {
        var items = LspMapping.ToCompletions(JsonDocument.Parse("""
            [ { "label": "@media", "documentation": { "kind": "plaintext", "value": "Defines a stylesheet." } },
              { "label": "@include", "documentation": "Includes a mixin." }, { "label": "x" } ]
            """).RootElement);

        Assert.Equal(new[] { "Defines a stylesheet.", "Includes a mixin.", null }, items.Select(i => i.Documentation));
    }
}
