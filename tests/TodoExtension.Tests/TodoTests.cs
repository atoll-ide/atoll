using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Atoll.Core.Extensions;
using TodoExtension;

namespace TodoExtension.Tests;

public sealed class TodoScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ide-todo-" + Guid.NewGuid().ToString("N"));

    public TodoScannerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Finds_marks_and_skips_build_hidden_and_binary_files()
    {
        var code = Write("src/a.cs", "class A\n{\n    // TODO: проверить null\n    int x; // FIXME(ivan) переполнение */\n    var s = \"TODO: в строке — не метка\";\n}\n");
        Write("page.html", "<p>текст TODO</p>\n<!-- HACK: временно -->\n");
        Write("docs/notes.md", "XXX и TODOS не считаются? TODOS — нет, XXX — да");
        Write("node_modules/lib/x.js", "// TODO: чужое");
        Write("bin/Debug/gen.cs", "// TODO: сгенерировано");
        Write(".git/COMMIT_EDITMSG", "TODO in a commit message");
        Write("img.png", "TODO");
        Write("data.txt", "TODO\0binary");

        var scanner = new TodoScanner();
        scanner.ScanAll(_root);

        var items = scanner.Items;
        Assert.Equal(4, items.Count);
        Assert.Equal(new TodoItem(Path.Combine(_root, "docs", "notes.md"), 0, 0, "XXX", "и TODOS не считаются? TODOS — нет, XXX — да"), items[0]);
        Assert.Equal(new TodoItem(Path.Combine(_root, "page.html"), 1, 5, "HACK", "временно"), items[1]);
        Assert.Equal(new TodoItem(code, 2, 7, "TODO", "проверить null"), items[2]);
        Assert.Equal(("FIXME", "ivan) переполнение"), (items[3].Kind, items[3].Text));
    }

    [Fact]
    public void A_saved_file_is_read_again_alone()
    {
        var path = Write("a.py", "# TODO: one\n");
        Write("b.py", "# HACK: two\n");
        var scanner = new TodoScanner();
        scanner.ScanAll(_root);

        File.WriteAllText(path, "x = 1\n# TODO: one\n# FIXME: three\n");
        Assert.True(scanner.Rescan(path));
        Assert.Equal(3, scanner.Count);
        Assert.Equal(1, scanner.Items.First(i => i.Kind == "TODO").Line);

        File.Delete(path);
        Assert.True(scanner.Rescan(path));
        Assert.Equal(1, scanner.Count);

        Assert.False(scanner.Rescan(Path.Combine(Path.GetTempPath(), "elsewhere.cs")));
        Assert.False(scanner.Rescan(Write("node_modules/z.js", "// TODO")) && scanner.Count != 1);
        Assert.Equal(1, scanner.Count);
    }
}

/// <summary>The real program, started by the IDE's own ExtensionSession: the protocol from end to end.</summary>
public sealed class TodoExtensionProcessTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly string _project = Path.Combine(Path.GetTempPath(), "ide-todo-proj-" + Guid.NewGuid().ToString("N"));
    private readonly Host _host;
    private readonly ExtensionSession _session;

    public TodoExtensionProcessTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, "src"));
        File.WriteAllText(Path.Combine(_project, "src", "a.cs"), "// TODO: первое\n");
        _host = new Host(_project);
        var folder = ExtensionFolder();
        _session = new ExtensionSession(
            new ExtensionStart("todo", "1.0.0", folder, new ProcessSpec { Command = "TodoExtension.exe" }, Path.Combine(_project, ".data")),
            _host);
    }

    public void Dispose()
    {
        _session.Dispose();
        try { Directory.Delete(_project, true); } catch (IOException) { }
    }

    /// <summary>Where the IDE build puts the extension: src/Atoll.App/bin/&lt;config&gt;/net10.0/plugins/TodoExtension.</summary>
    private static string ExtensionFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        var config = dir.Parent!.Name; // tests/TodoExtension.Tests/bin/<config>/net10.0
        while (!File.Exists(Path.Combine(dir.FullName, "Atoll.slnx")))
        {
            dir = dir.Parent!;
        }

        return Path.Combine(dir.FullName, "src", "Atoll.App", "bin", config, "net10.0", "plugins", "TodoExtension");
    }

    [Fact]
    public async Task Opens_the_tab_goes_to_a_line_and_follows_saves()
    {
        var clock = Stopwatch.StartNew();
        var view = await _session.OpenViewAsync("todo.list").WaitAsync(Wait);
        var firstOpenMs = clock.ElapsedMilliseconds;

        var tree = Tree(view);
        var file = Assert.Single(tree.Rows);
        Assert.Equal("a.cs", file.Label);
        var mark = Assert.Single(file.Children);
        Assert.Equal(("TODO", "первое"), (mark.Badge, mark.Label));

        // A click on the mark opens the file at its line.
        await _session.SendViewEventAsync("todo.list", "items", "select", mark.Id).WaitAsync(Wait);
        await WaitFor(() => _host.Opened.Count == 1);
        Assert.Equal((Path.Combine(_project, "src", "a.cs"), 0, 3), _host.Opened.Single());

        // A saved file comes back as a new tab description.
        var b = Path.Combine(_project, "src", "b.cs");
        File.WriteAllText(b, "// FIXME: второе\n");
        _session.NotifyEvent("file/saved", new { path = b });
        await WaitFor(() => _host.Views.TryGetValue("todo.list", out var updated) && Tree(updated).Rows.Count == 2);

        // The filter is answered with the new contents right away.
        var filtered = await _session.SendViewEventAsync("todo.list", "filter", "submit", "FIXME").WaitAsync(Wait);
        Assert.Equal("b.cs", Assert.Single(Tree(filtered.GetProperty("content")).Rows).Label);

        await _session.ExecuteCommandAsync("todo.refresh").WaitAsync(Wait);
        await WaitFor(() => _host.Status?.StartsWith("TODO: найдено 2") == true);

        Assert.True(firstOpenMs < 5000, $"первое открытие вкладки заняло {firstOpenMs} мс");
    }

    [Fact]
    public async Task Turning_it_off_ends_the_process()
    {
        await _session.EnsureStartedAsync().WaitAsync(Wait);
        var process = Process.GetProcessById(_session.ProcessId!.Value);

        _session.Dispose();

        Assert.True(process.WaitForExit(10000));
    }

    private static ListNode Tree(JsonElement content)
    {
        var stack = Assert.IsType<StackNode>(ViewParser.Parse(content));
        return Assert.IsType<ListNode>(stack.Children[^1]);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > until)
            {
                throw new TimeoutException("условие не выполнилось");
            }

            await Task.Delay(20);
        }
    }

    private sealed class Host : IExtensionHostSide
    {
        public Host(string root) => RootFolder = root;

        public readonly ConcurrentQueue<(string, int, int)> Opened = new();
        public readonly ConcurrentDictionary<string, JsonElement> Views = new();
        public volatile string? Status;

        public string? RootFolder { get; }
        public bool IsDarkTheme => true;
        public string? ActiveFile => null;

        public void SetStatus(string text) => Status = text;
        public Task<string?> ShowMessageAsync(string kind, string text, IReadOnlyList<string> buttons) => Task.FromResult<string?>(null);
        public Task<string?> AskInputAsync(string title, string prompt, string value) => Task.FromResult<string?>(null);

        public Task OpenFileAsync(string path, int line, int character)
        {
            Opened.Enqueue((path, line, character));
            return Task.CompletedTask;
        }

        public void OpenDiff(string title, string path, string diff) { }
        public void UpdateView(string viewId, JsonElement content) => Views[viewId] = content;
        public void Log(string extensionId, string text) { }
    }
}
