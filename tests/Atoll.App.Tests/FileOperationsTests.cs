using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Atoll.App.Workspace;
using Atoll.Core.Debugging;
using Atoll.Core.Editing;
using Atoll.Sdk;

namespace Atoll.App.Tests;

/// <summary>Creating, renaming and deleting files while they are open.</summary>
[Collection(WindowTests.Name)]
public class FileOperationsTests(WindowFixture fixture)
{
    private string Project => Path.GetDirectoryName(fixture.On(w => w.OpenPathsForTests.First(p => p.EndsWith("notes.txt", StringComparison.Ordinal))))!;

    [Fact]
    public async Task A_renamed_folder_takes_its_open_files_along()
    {
        var project = Project;
        var old = Path.Combine(project, "src", "main.py");
        await fixture.OnAsync(w => w.CreateForTestsAsync(old));
        fixture.On(w =>
        {
            w.TypeForTests("one\ntwo\nthree");
            w.BreakpointsForTests.Toggle(old, 2);
            return 0;
        });
        Assert.Equal((old, "one\ntwo\nthree", true, 13), fixture.On(w => w.ActiveForTests));
        var before = fixture.On(w => w.OpenPathsForTests.Count);

        Assert.True(await fixture.OnAsync(w => w.MoveForTestsAsync(Path.Combine(project, "src"), Path.Combine(project, "lib"))));

        var now = Path.Combine(project, "lib", "main.py");
        Assert.Equal((now, "one\ntwo\nthree", true, 13), fixture.On(w => w.ActiveForTests));
        Assert.Equal(before, fixture.On(w => w.OpenPathsForTests.Count));
        Assert.Equal("", File.ReadAllText(now)); // the edits are still not saved
        Assert.Equal(2, Assert.Single(fixture.On(w => w.BreakpointsForTests.For(now))).Line);

        // Only the case of letters
        var upper = Path.Combine(project, "lib", "Main.py");
        Assert.True(await fixture.OnAsync(w => w.MoveForTestsAsync(now, upper)));
        Assert.Equal((upper, "one\ntwo\nthree", true, 13), fixture.On(w => w.ActiveForTests));

        await fixture.OnAsync(w => w.DeleteForTestsAsync(Path.Combine(project, "lib")));
        Assert.DoesNotContain(fixture.On(w => w.OpenPathsForTests), p => p.EndsWith("ain.py", StringComparison.Ordinal));
        Assert.DoesNotContain("lib", fixture.On(w => w.TreeForTests));
        Assert.False(Directory.Exists(Path.Combine(project, "lib")));
    }

    [Fact]
    public async Task Enter_in_the_tree_opens_files_and_folders()
    {
        var project = Project;
        var file = Path.Combine(project, "keys", "inner.txt");
        await fixture.OnAsync(w => w.CreateForTestsAsync(file));
        fixture.On(w => w.RunCommandForTests("tabs.closeAll"));
        Assert.True(fixture.On(w => w.FocusRowForTests(file)));
        fixture.On(w =>
        {
            w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            return 0;
        });
        await Task.Delay(300);
        Assert.Equal([file], fixture.On(w => w.OpenPathsForTests));

        Assert.True(fixture.On(w => w.FocusRowForTests(Path.Combine(project, "keys"))));
        fixture.On(w =>
        {
            w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            return 0;
        });
        Assert.DoesNotContain("inner.txt", fixture.On(w => w.TreeForTests));

        await fixture.OnAsync(w => w.DeleteForTestsAsync(Path.Combine(project, "keys")));
        await fixture.OnAsync(w => w.OpenForTestsAsync(project, Path.Combine(project, "notes.txt")));
    }

    [Fact]
    public async Task The_keyboard_stays_in_the_tree()
    {
        var project = Project;
        var old = Path.Combine(project, "kept.txt");
        await fixture.OnAsync(w => w.CreateForTestsAsync(old));
        Assert.True(fixture.On(w => w.FocusRowForTests(old)));

        await fixture.OnAsync(w => w.RenameInTreeForTestsAsync(old, Path.Combine(project, "renamed.txt")));
        Assert.Equal("renamed.txt", fixture.On(w => w.FocusedRowForTests));

        await fixture.OnAsync(w => w.DeleteInTreeForTestsAsync(Path.Combine(project, "renamed.txt")));
        Assert.NotNull(fixture.On(w => w.FocusedRowForTests));
    }

    [Fact]
    public async Task A_file_open_in_both_halves_stays_in_both()
    {
        var project = Project;
        var old = Path.Combine(project, "both.txt");
        await fixture.OnAsync(w => w.CreateForTestsAsync(old));
        fixture.On(w => w.RunCommandForTests("editor.splitRight"));
        Assert.Equal(2, fixture.On(w => w.OpenPathsForTests.Count(p => p == old)));

        var now = Path.Combine(project, "halves.txt");
        Assert.True(await fixture.OnAsync(w => w.MoveForTestsAsync(old, now)));

        Assert.Equal(2, fixture.On(w => w.OpenPathsForTests.Count(p => p == now)));
        Assert.DoesNotContain(old, fixture.On(w => w.OpenPathsForTests));
        Assert.Equal(now, fixture.On(w => w.ActiveForTests).Path);
        await fixture.OnAsync(w => w.DeleteForTestsAsync(now));
    }

    [Fact]
    public async Task Cut_and_paste_moves_and_the_imports_follow()
    {
        var project = Project;
        var main = Path.Combine(project, "app.mjs");
        var helper = Path.Combine(project, "helper.mjs");
        await fixture.OnAsync(w => w.CreateForTestsAsync(helper));
        await fixture.OnAsync(w => w.CreateForTestsAsync(main));
        fixture.On(w =>
        {
            w.TypeForTests("import './helper.mjs'");
            return 0;
        });
        var folder = Directory.CreateDirectory(Path.Combine(project, "lib")).FullName;
        var features = new MoveFeatures(new FileTextEdit(main, 0, 8, 0, 20, "./lib/helper.mjs"), new FileTextEdit(helper, 0, 0, 0, 0, "// moved"));
        using var registered = fixture.On(w => w.EditorServiceForTests.AddLanguageFeatures(features));

        await fixture.OnAsync(w => w.ToClipboardForTestsAsync(helper, cut: true));
        await fixture.OnAsync(w => w.PasteForTestsAsync(folder));

        var moved = Path.Combine(folder, "helper.mjs");
        Assert.Equal((helper, moved), features.Asked);
        Assert.True(File.Exists(moved));
        Assert.False(File.Exists(helper));
        fixture.On(w =>
        {
            string Text(string path) => w.EditorServiceForTests.OpenDocuments.Single(d => d.FilePath == path).GetText();
            Assert.Equal("import './lib/helper.mjs'", Text(main));
            Assert.Equal("// moved", Text(moved)); // an edit of the moved file itself went with it
            return 0;
        });

        // A copy, twice: the second gets another name. Then a name that is taken: nothing is replaced.
        await fixture.OnAsync(w => w.ToClipboardForTestsAsync(moved, cut: false));
        await fixture.OnAsync(w => w.PasteForTestsAsync(folder));
        Assert.True(File.Exists(Path.Combine(folder, "helper copy.mjs")));
        await File.WriteAllTextAsync(helper, "another");
        Assert.False(await fixture.OnAsync(w => w.MoveIntoForTestsAsync(moved, project)));
        Assert.Equal("another", await File.ReadAllTextAsync(helper));

        foreach (var path in new[] { main, helper, folder })
        {
            await fixture.OnAsync(w => w.DeleteForTestsAsync(path));
        }
    }

    [Fact]
    public async Task A_file_dragged_onto_a_folder_of_the_tree_goes_there_after_a_question()
    {
        var project = Project;
        var file = Path.Combine(project, "dragged.txt");
        var inside = Path.Combine(project, "target", "inside.txt");
        await fixture.OnAsync(w => w.CreateForTestsAsync(inside));
        await fixture.OnAsync(w => w.CreateForTestsAsync(file));
        var rows = fixture.On(w => w.TreeForTests.Count);

        // A drag that ends where the file already is asks nothing; Cancel leaves everything as it was.
        Assert.False(Drag("dragged.txt", "notes.txt", Key.Escape));
        Assert.True(Drag("dragged.txt", "target", Key.Escape));
        Assert.True(File.Exists(file));
        Assert.Equal(rows, fixture.On(w => w.TreeForTests.Count)); // the folder did not fold

        // A folder does not go into itself, and does not open in the editor.
        Assert.False(Drag("target", "inside.txt", Key.Escape));

        Assert.True(Drag("dragged.txt", "target", Key.Enter));
        var moved = Path.Combine(project, "target", "dragged.txt");
        for (var i = 0; i < 100 && !fixture.On(w => w.OpenPathsForTests.Contains(moved)); i++)
        {
            await Task.Delay(50);
        }

        Assert.Contains(moved, fixture.On(w => w.OpenPathsForTests));
        Assert.False(File.Exists(file));
        await fixture.OnAsync(w => w.DeleteForTestsAsync(Path.Combine(project, "target")));
    }

    /// <summary>With the real mouse events; the question, if there is one, gets the key. Whether there was one.</summary>
    private bool Drag(string from, string to, Key answer) => fixture.On(w =>
    {
        var start = RowCenter(w, from);
        var end = RowCenter(w, to);
        w.MouseMove(start);
        w.MouseDown(start, MouseButton.Left);
        w.MouseMove(start + new Point(0, 8), RawInputModifiers.LeftMouseButton);
        w.MouseMove(end, RawInputModifiers.LeftMouseButton);
        w.MouseUp(end, MouseButton.Left);
        WindowFixture.Settle();
        if (w.OwnedWindows.SingleOrDefault() is not { } question)
        {
            return false;
        }

        question.KeyPress(answer, RawInputModifiers.None, PhysicalKey.None, null);
        WindowFixture.Settle();
        Assert.Empty(w.OwnedWindows);
        return true;
    });

    private static Point RowCenter(MainWindow w, string name)
    {
        var row = w.FileList.Items.OfType<FileTreeRow>().Single(r => r.Name == name);
        w.FileList.ScrollIntoView(row);
        WindowFixture.Settle();
        var box = w.FileList.ContainerFromItem(row)!;
        return box.TranslatePoint(new Point(60, box.Bounds.Height / 2), w)!.Value;
    }

    /// <summary>A language server that answers only about moved files.</summary>
    private sealed class MoveFeatures(params FileTextEdit[] edits) : ILanguageFeatures
    {
        public (string From, string To) Asked { get; private set; }

        public Task<WorkspaceEdit?> GetMoveEditsAsync(string from, string to, CancellationToken cancellationToken)
        {
            Asked = (from, to);
            return Task.FromResult<WorkspaceEdit?>(new WorkspaceEdit(edits));
        }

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

    [Fact]
    public async Task Save_as_writes_the_new_file_and_leaves_the_first()
    {
        var project = Project;
        var first = Path.Combine(project, "first.txt");
        await fixture.OnAsync(w => w.CreateForTestsAsync(first));
        fixture.On(w =>
        {
            w.TypeForTests("draft");
            return 0;
        });

        var second = Path.Combine(project, "second.txt");
        await fixture.OnAsync(w => w.SaveAsForTestsAsync(second));

        Assert.Equal((second, "draft", false, 5), fixture.On(w => w.ActiveForTests));
        Assert.Equal("draft", File.ReadAllText(second));
        Assert.Equal("", File.ReadAllText(first));
        Assert.DoesNotContain(first, fixture.On(w => w.OpenPathsForTests));
        Assert.Contains("second.txt", fixture.On(w => w.TreeForTests));
        await fixture.OnAsync(w => w.DeleteForTestsAsync(second));
    }
}
