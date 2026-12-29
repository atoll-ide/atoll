using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Reflection;
using System.Text.Json;
using Atoll.Core.Editing;
using Atoll.Core.Languages;
using Atoll.Core.Rpc;
using Atoll.Languages;
using Atoll.Languages.Lsp;
using Atoll.Sdk;

namespace Atoll.App.Tests;

/// <summary>A main language server and an additional one (a linter) for the same file, in the real editor.</summary>
[Collection(WindowTests.Name)]
public class SeveralServersTests(WindowFixture fixture) : IAsyncLifetime
{
    private readonly FakeServer _main = new("main");
    private readonly FakeServer _linter = new("linter");
    private LanguageServerManager _manager = null!;
    private IEditorDocument _document = null!;
    private string _file = "";
    private string _config = "";

    public async Task InitializeAsync()
    {
        var project = Path.GetDirectoryName(fixture.On(w => w.OpenPathsForTests.First(p => p.EndsWith("notes.txt", StringComparison.Ordinal))))!;
        _file = Path.Combine(project, "two-servers.txt");
        _config = Path.Combine(project, "linter.config.js");
        await fixture.OnAsync(w => w.CreateForTestsAsync(_file));
        fixture.On(w =>
        {
            w.TypeForTests("bad code");
            _document = w.EditorServiceForTests.OpenDocuments.Single(d => d.FilePath == _file);
            return 0;
        });
    }

    public async Task DisposeAsync()
    {
        fixture.On(_ =>
        {
            _manager.Dispose();
            return 0;
        });
        File.Delete(_config);
        await fixture.OnAsync(w => w.DeleteForTestsAsync(_file));
    }

    private FakeHost Start()
    {
        var host = DispatchProxy.Create<IIdeHost, FakeHost>();
        var fake = (FakeHost)(object)host;
        ServerDefinition Define(string id, bool additional) => new()
        {
            Id = id, Name = id, Languages = [_document.LanguageId], Additional = additional, Formats = additional,
            WhenFiles = additional ? ["linter.config.*"] : [],
            Abbreviations = additional && _linter.Abbreviation is not null,
            PullDiagnostics = additional && _linter.Pulled,
            Answers = additional ? new() { ["linter/noLibrary"] = new ServerAnswer { Result = "told", Message = "install it" } } : new(),
        };

        fixture.On(w =>
        {
            fake.Editor = w.EditorServiceForTests;
            fake.Root = Path.GetDirectoryName(_file)!;
            var folder = Path.Combine(Path.GetTempPath(), "atoll-no-servers");
            _manager = new LanguageServerManager(host, [Define("linter", true), Define("main", false)],
                new ServerInstaller(folder, folder, new NodeRuntime(folder)), new LanguagesSettings())
            {
                ConnectForTests = d => (d.Id == "main" ? _main : _linter).Connect(),
            };
            _manager.SetDefinitions(_manager.Definitions); // the constructor saw no servers to connect to
            return 0;
        });
        return fake;
    }

    private void Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!fixture.On(_ => condition()))
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "waited too long");
            Thread.Sleep(20);
        }
    }

    private string[] Problems() => ((Editor.EditorDocument)_document).Diagnostics.Select(d => d.Message).Order().ToArray();

    private Task<T> Ask<T>(Func<CancellationToken, Task<T>> ask) => fixture.OnAsync(_ => ask(CancellationToken.None));

    private CodeCompletionRequest Completion() => new(_document, 0, 0, "", null, true, new ScopeContext("plaintext", false, false), "");

    [Fact]
    public async Task Both_answer_and_the_main_one_alone_where_there_is_one_answer()
    {
        File.WriteAllText(_config, "");
        Start();
        Until(() => Problems() is ["linter problem", "main problem"]);

        var actions = await Ask(t => _manager.GetCodeActionsAsync(_document, 0, 0, t));
        Assert.Equal(["main fix", "linter fix"], actions!.Select(a => a.Title));
        Assert.Equal("main problem", _main.SentDiagnostics); // each gets back its own
        Assert.Equal("linter problem", _linter.SentDiagnostics);

        Assert.Equal(["main item", "linter item"], (await fixture.OnAsync(_ => GetCompletions())).Select(i => i.Label));
        var hover = await Ask(t => _manager.GetHoverAsync(_document, 0, t));
        Assert.Contains("main hover", hover!.Markdown);
        Assert.Contains("linter hover", hover.Markdown);

        var edit = await Ask(t => _manager.FormatAsync(_document, null, new FormattingOptions(4, true), t));
        Assert.Equal("linter format", Assert.Single(edit!).NewText); // the project has its config

        await Ask(t => _manager.RenameAsync(_document, 0, "x", t));
        Assert.Contains("textDocument/rename", _main.Asked);
        Assert.DoesNotContain("textDocument/rename", _linter.Asked);

        var changes = _linter.Changes;
        fixture.On(w =>
        {
            w.TypeForTests("!");
            return 0;
        });
        Until(() => _main.Changes > 0 && _linter.Changes > changes);
    }

    [Fact]
    public async Task A_slow_or_fallen_linter_does_not_disturb_the_main_server()
    {
        File.WriteAllText(_config, "");
        Start();
        Until(() => Problems().Length == 2);

        _linter.Delay = TimeSpan.FromSeconds(5);
        await fixture.OnAsync(_ => GetCompletions());
        var clock = Stopwatch.StartNew();
        Assert.Equal(["main item"], (await fixture.OnAsync(_ => GetCompletions())).Select(i => i.Label));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"completion took {clock.ElapsedMilliseconds} ms");

        // It crashes: only its problems go away, it starts again; the main one is not started a second time.
        _linter.Delay = TimeSpan.Zero;
        _linter.Problem = "linter again";
        _linter.Crash();
        Until(() => Problems() is ["linter again", "main problem"]);
        Assert.Equal((1, 2), (_main.Starts, _linter.Starts));

        // Crashing again and again: left off, the main one still works.
        for (var starts = 3; starts <= 4; starts++)
        {
            _linter.Crash();
            Until(() => _linter.Starts == starts && Problems().Length == 2);
        }

        _linter.Crash();
        Until(() => Problems() is ["main problem"]);
        fixture.On(_ =>
        {
            _manager.SetDefinitions(_manager.Definitions);
            return 0;
        });
        Assert.Equal((1, 4), (_main.Starts, _linter.Starts));
        Assert.Equal(["main item"], (await fixture.OnAsync(_ => GetCompletions())).Select(i => i.Label));
    }

    [Fact]
    public async Task A_linter_starts_only_in_a_project_with_its_config()
    {
        var host = Start();
        Until(() => Problems() is ["main problem"]);
        Assert.Equal(0, _linter.Starts);
        var edit = await Ask(t => _manager.FormatAsync(_document, null, new FormattingOptions(4, true), t));
        Assert.Equal("main format", Assert.Single(edit!).NewText);

        // The config appears while the file is open
        File.WriteAllText(_config, "");
        fixture.On(_ =>
        {
            host.Save(_config);
            return 0;
        });
        Until(() => Problems().Length == 2);
        Assert.Equal((1, 1), (_main.Starts, _linter.Starts));
    }

    [Fact]
    public async Task A_linter_that_does_not_send_its_problems_is_asked_for_them()
    {
        _linter.Pulled = true;
        File.WriteAllText(_config, "");
        var host = Start();
        Until(() => Problems() is ["linter problem", "main problem"]);

        _linter.Problem = "after typing";
        fixture.On(w =>
        {
            w.TypeForTests("!");
            return 0;
        });
        Until(() => Problems() is ["after typing", "main problem"]);

        _linter.Problem = "after its config";
        fixture.On(_ =>
        {
            host.Save(_config);
            return 0;
        });
        Until(() => Problems() is ["after its config", "main problem"]);

        // Its own request gets the answer of plugin.json, the user the message, once.
        Assert.Equal("told", (await _linter.RequestAsync("linter/noLibrary")).GetString());
        await _linter.RequestAsync("linter/noLibrary");
        Until(() => host.Statuses.Contains("linter: install it"));
        Assert.Single(host.Statuses, s => s == "linter: install it");
    }

    [Fact]
    public async Task Fix_all_asks_the_linter_and_a_formatter_without_an_answer_leaves_the_file_to_the_main_server()
    {
        File.WriteAllText(_config, "");
        _linter.Formats = false;
        Start();
        Until(() => Problems().Length == 2);

        var edit = await Ask(t => _manager.FormatAsync(_document, null, new FormattingOptions(4, true), t));
        Assert.Equal("main format", Assert.Single(edit!).NewText);

        Assert.Equal(1, await Ask(t => _manager.FixAllAsync(_document, t)));
        Assert.StartsWith("fixed", fixture.On(_ => _document.GetText()));
        Assert.Equal("source.fixAll", _linter.AskedOnly);
        Assert.Null(_main.AskedOnly);
    }

    [Fact]
    public async Task An_abbreviation_replaces_all_that_was_typed_and_comes_before_its_longer_tags()
    {
        _linter.Abbreviation = "bad code"; // what the file has: "bad " stands for "ul>"
        File.WriteAllText(_config, "");
        Start();
        Until(() => Problems().Length == 2);

        var items = await fixture.OnAsync(_ => _manager.GetCompletionsAsync(
            new CodeCompletionRequest(_document, 8, 4, "code", null, true, new ScopeContext("html", false, false), "ad "), CancellationToken.None));
        var abbreviations = CompletionRanking.Filter("code", items.Where(i => i.DependsOnTypedText));
        Assert.Equal(["bad code", "coded"], abbreviations.Select(i => i.Label));
        Assert.Equal(("bad ", "<bad code>"), (abbreviations[0].ReplacesBefore, abbreviations[0].InsertText));

        var inScript = await fixture.OnAsync(_ => _manager.GetCompletionsAsync(
            new CodeCompletionRequest(_document, 8, 4, "code", null, true, new ScopeContext("javascript", false, false), "ad "), CancellationToken.None));
        Assert.DoesNotContain(inScript, i => i.DependsOnTypedText);
    }

    private Task<IReadOnlyList<CodeCompletionItem>> GetCompletions() => _manager.GetCompletionsAsync(Completion(), CancellationToken.None);

    /// <summary>A language server in this process, answering everything with its name.</summary>
    private sealed class FakeServer(string name)
    {
        private RpcConnection? _connection;
        private int _starts;
        private int _changes;

        public string Problem { get; set; } = name + " problem";
        public TimeSpan Delay { get; set; }
        public int Starts => _starts;
        public int Changes => _changes;
        public string? SentDiagnostics { get; private set; }
        public bool Pulled { get; set; }
        public string? Abbreviation { get; set; }
        public bool Formats { get; set; } = true;
        public string? AskedOnly { get; private set; }
        private string _uri = "";

        public Task<JsonElement> RequestAsync(string method) => _connection!.RequestAsync(method, new { }, CancellationToken.None);
        public ConcurrentBag<string> Asked { get; } = new();

        public RpcConnection Connect()
        {
            Interlocked.Increment(ref _starts);
            var toServer = new Pipe();
            var toClient = new Pipe();
            var server = new RpcConnection(toServer.Reader.AsStream(), toClient.Writer.AsStream());
            server.RequestHandler = (method, parameters) => AnswerAsync(method, parameters);
            server.NotificationReceived += (method, parameters) =>
            {
                if (method == "textDocument/didOpen")
                {
                    _uri = parameters.GetProperty("textDocument").GetProperty("uri").GetString()!;
                    if (Pulled)
                    {
                        return;
                    }

                    server.Notify("textDocument/publishDiagnostics", new
                    {
                        uri = parameters.GetProperty("textDocument").GetProperty("uri").GetString(),
                        diagnostics = new[] { new { range = Range(0, 3), severity = 1, message = Problem } },
                    });
                }
                else if (method == "textDocument/didChange")
                {
                    Interlocked.Increment(ref _changes);
                }
            };
            _connection = server;
            return new RpcConnection(toClient.Reader.AsStream(), toServer.Writer.AsStream());
        }

        public void Crash() => _connection!.Dispose();

        private static object Range(int from, int to) => new { start = new { line = 0, character = from }, end = new { line = 0, character = to } };

        private async Task<object?> AnswerAsync(string method, JsonElement parameters)
        {
            Asked.Add(method);
            if (method != "initialize" && Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay);
            }

            switch (method)
            {
                case "initialize":
                    return new
                    {
                        capabilities = new
                        {
                            textDocumentSync = 2, hoverProvider = true, codeActionProvider = true, renameProvider = true,
                            documentFormattingProvider = true, completionProvider = new { },
                        },
                    };
                case "textDocument/diagnostic":
                    return new { kind = "full", items = new[] { new { range = Range(0, 3), severity = 1, message = Problem } } };
                case "textDocument/codeAction" when parameters.GetProperty("context").TryGetProperty("only", out var only):
                    AskedOnly = only[0].GetString();
                    return new[]
                    {
                        new
                        {
                            title = "fix all", kind = "source.fixAll.linter",
                            edit = new { changes = new Dictionary<string, object> { [_uri] = new[] { new { range = Range(0, 3), newText = "fixed" } } } },
                        },
                    };
                case "textDocument/codeAction":
                    SentDiagnostics = string.Join(", ", parameters.GetProperty("context").GetProperty("diagnostics").EnumerateArray()
                        .Select(d => d.GetProperty("message").GetString()));
                    return new[] { new { title = name + " fix", kind = "quickfix", edit = new { changes = new { } } } };
                case "textDocument/completion" when Abbreviation is { } typed:
                    object Tag(string label) => new { label, insertTextFormat = 2, textEdit = new { range = Range(0, typed.Length), newText = $"<{label}>" } };
                    return new[] { Tag(typed), Tag("coded") };
                case "textDocument/completion":
                    return new[] { new { label = name + " item" } };
                case "textDocument/hover":
                    return new { contents = name + " hover" };
                case "textDocument/formatting":
                    return Formats ? new[] { new { range = Range(0, 0), newText = name + " format" } } : null;
                default:
                    return null;
            }
        }
    }

    public class FakeHost : DispatchProxy
    {
        private Action<string>? _saved;

        public IEditorService Editor { get; set; } = null!;
        public string Root { get; set; } = "";

        public ConcurrentBag<string> Statuses { get; } = new();

        public void Save(string path) => _saved?.Invoke(path);

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "get_" + nameof(IIdeHost.Editor):
                    return Editor;
                case "get_" + nameof(IIdeHost.RootFolder):
                    return Root;
                case nameof(IIdeHost.IsTrusted):
                    return true;
                case "add_" + nameof(IIdeHost.FileSaved):
                    _saved += (Action<string>)args![0]!;
                    return null;
                case nameof(IIdeHost.SetStatus):
                    Statuses.Add((string)args![0]!);
                    return null;
                case var name when name.StartsWith("add_", StringComparison.Ordinal) || name.StartsWith("remove_", StringComparison.Ordinal):
                    return null;
                default:
                    throw new NotSupportedException(method.Name);
            }
        }
    }
}
