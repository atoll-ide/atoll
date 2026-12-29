using System.Diagnostics;
using System.Text.Json;
using Avalonia.Media;
using AvaloniaEdit;
using Atoll.Core.Editing;
using Atoll.Languages.Lsp;
using Atoll.Sdk;

namespace Atoll.App.Tests;

/// <summary>What a language server says about names, in the real editor.</summary>
[Collection(WindowTests.Name)]
public class SemanticColorsTests(WindowFixture fixture) : IAsyncLifetime
{
    private readonly FakeFeatures _server = new();
    private string _file = "";
    private IDisposable? _added;

    public async Task InitializeAsync()
    {
        var project = Path.GetDirectoryName(fixture.On(w => w.OpenPathsForTests.First(p => p.EndsWith("notes.txt", StringComparison.Ordinal))))!;
        _file = Path.Combine(project, "names.ts");
        await fixture.OnAsync(w => w.CreateForTestsAsync(_file));
        fixture.On(w =>
        {
            w.TypeForTests("width = other");
            _added = w.EditorServiceForTests.AddLanguageFeatures(_server);
            return 0;
        });
    }

    public async Task DisposeAsync()
    {
        fixture.On(w =>
        {
            _added?.Dispose();
            w.EditorPrefsForTests.SemanticColors = true;
            w.ApplyEditorSettingsForTests();
            return 0;
        });
        await fixture.OnAsync(w => w.DeleteForTestsAsync(_file));
    }

    /// <summary>The brush the character at an offset is drawn with.</summary>
    private static (string Color, bool Crossed) Look(TextEditor editor, int offset)
    {
        var view = editor.TextArea.TextView;
        view.EnsureVisualLines();
        var line = view.GetVisualLine(editor.Document.GetLineByOffset(offset).LineNumber)!;
        var element = line.Elements.First(e => e.DocumentLength > 0 && line.FirstDocumentLine.Offset + e.RelativeTextOffset + e.DocumentLength > offset);
        var brush = (ISolidColorBrush)element.TextRunProperties.ForegroundBrush!;
        return ($"{brush.Color}/{brush.Opacity:0.00}", element.TextRunProperties.TextDecorations?.Count > 0);
    }

    private (string Color, bool Crossed) At(int offset) => fixture.On(w => Look(w.EditorForTests, offset));

    private void Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "waited too long");
            Thread.Sleep(20);
        }
    }

    private IEditorDocument Document(MainWindow w) => w.EditorServiceForTests.OpenDocuments.Single(d => d.FilePath == _file);

    private void ServerKnowsMore() => fixture.On(w =>
    {
        w.EditorServiceForTests.LanguageFeaturesChanged(Document(w));
        return 0;
    });

    [Fact]
    public void Names_get_colors_that_follow_typing_and_can_be_turned_off()
    {
        var plain = At(0).Color;
        _server.Type = "class"; // a color of its own in the default theme
        ServerKnowsMore();
        Until(() => At(0).Color != plain);
        var type = At(0).Color;
        Assert.Equal(plain, At(8).Color); // "other": nothing was said about it

        // The server is silent now; what it said moves with the text.
        _server.Type = null;
        fixture.On(w =>
        {
            w.EditorForTests.Document.Insert(0, "  ");
            w.EditorForTests.Document.Insert(7, "s"); // "widths"
            return 0;
        });
        Assert.Equal((type, type, plain), (At(2).Color, At(7).Color, At(11).Color));

        fixture.On(w =>
        {
            w.EditorPrefsForTests.SemanticColors = false;
            w.ApplyEditorSettingsForTests();
            return 0;
        });
        Assert.Equal(plain, At(2).Color);
    }

    [Fact]
    public void Unnecessary_code_is_faded_and_deprecated_crossed_out()
    {
        var plain = At(0);
        void Problems(params EditorDiagnostic[] list) => fixture.On(w =>
        {
            w.EditorServiceForTests.SetDiagnostics(Document(w), "test", list);
            return 0;
        });

        Problems(new EditorDiagnostic(0, 5, DiagnosticSeverity.Hint, "unused") { IsUnnecessary = true },
            new EditorDiagnostic(8, 13, DiagnosticSeverity.Hint, "old") { IsDeprecated = true });
        Assert.EndsWith("/0.55", At(0).Color);
        Assert.False(At(0).Crossed);
        Assert.True(At(8).Crossed);
        Problems();
        Assert.Equal(plain, At(0));
        Assert.False(At(8).Crossed);
    }

    [Fact]
    public void Tokens_of_a_server_are_read_by_its_legend()
    {
        using var capabilities = JsonDocument.Parse("""
            { "semanticTokensProvider": { "range": true, "full": false,
              "legend": { "tokenTypes": ["keyword", "parameter", "class"], "tokenModifiers": ["static", "readonly"] } } }
            """);
        // line 0: a keyword (left to the grammar) at 0, a parameter at 8; then one past the end of the text.
        using var answer = JsonDocument.Parse("""{ "data": [0,0,5,0,0, 0,8,5,1,3, 7,0,9,2,0] }""");
        var legend = SemanticLegend.Read(capabilities.RootElement)!;
        Assert.False(legend.Full);
        var token = Assert.Single(fixture.On(w => legend.ToTokens(answer.RootElement, Document(w))));
        Assert.Equal((8, 13, "parameter"), (token.StartOffset, token.EndOffset, token.Type));
        Assert.Equal(["static", "readonly"], token.Modifiers);
        using var none = JsonDocument.Parse("""{ "semanticTokensProvider": null }""");
        Assert.Null(SemanticLegend.Read(none.RootElement));
    }

    /// <summary>Says that the first five characters are a name of the type.</summary>
    private sealed class FakeFeatures : ILanguageFeatures
    {
        public string? Type { get; set; }

        public Task<IReadOnlyList<SemanticToken>?> GetSemanticTokensAsync(IEditorDocument document, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SemanticToken>?>(Type is { } type ? [new SemanticToken(0, 5, type, [])] : null);

        public Task<IReadOnlyList<FileTextEdit>?> FormatAsync(IEditorDocument document, (int Start, int End)? range, FormattingOptions options, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<FileTextEdit>?>(null);
        public Task<RenameTarget?> PrepareRenameAsync(IEditorDocument document, int offset, CancellationToken cancellationToken) => Task.FromResult<RenameTarget?>(null);
        public Task<WorkspaceEdit?> RenameAsync(IEditorDocument document, int offset, string newName, CancellationToken cancellationToken) => Task.FromResult<WorkspaceEdit?>(null);
        public Task<IReadOnlyList<SourceLocation>?> FindAsync(NavigationKind kind, IEditorDocument document, int offset, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SourceLocation>?>(null);
        public Task<IReadOnlyList<DocumentSymbolInfo>?> GetDocumentSymbolsAsync(IEditorDocument document, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<DocumentSymbolInfo>?>(null);
        public Task<IReadOnlyList<WorkspaceSymbolInfo>?> GetWorkspaceSymbolsAsync(string query, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<WorkspaceSymbolInfo>?>(null);
        public Task<IReadOnlyList<CodeActionInfo>?> GetCodeActionsAsync(IEditorDocument document, int start, int end, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CodeActionInfo>?>(null);
        public Task<string?> RunCodeActionAsync(CodeActionInfo action, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public Task<IReadOnlyList<FoldingRangeInfo>?> GetFoldingRangesAsync(IEditorDocument document, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<FoldingRangeInfo>?>(null);
        public Task<IReadOnlyList<HighlightRange>?> GetHighlightsAsync(IEditorDocument document, int offset, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HighlightRange>?>(null);
    }
}
