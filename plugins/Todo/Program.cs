using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Rpc;

namespace TodoExtension;

/// <summary>
/// The TODO extension: a program the IDE starts and talks to over stdin/stdout (JSON-RPC with
/// Content-Length framing, see docs/extensions.md). Nothing may be written to stdout but messages.
/// </summary>
public static class Program
{
    private const string ViewId = "todo.list";
    private const string TreeId = "items";

    private static readonly TodoScanner Scanner = new();
    private static readonly object Lock = new();
    private static RpcConnection _ide = null!;
    private static string _filter = "";
    private static bool _viewOpen;
    private static bool _scanned;
    private static long _scanMs;

    public static async Task<int> Main()
    {
        var done = new TaskCompletionSource();
        _ide = new RpcConnection(Console.OpenStandardInput(), Console.OpenStandardOutput());
        _ide.RequestHandler = OnRequest;
        _ide.NotificationReceived += OnNotification;
        _ide.Exited += () => done.TrySetResult(); // the IDE is gone: so are we
        await done.Task;
        return 0;
    }

    private static object? OnRequest(string method, JsonElement p)
    {
        switch (method)
        {
            case "initialize":
                lock (Lock)
                {
                    Scanner.ScanAll(null); // remember nothing from before
                    _root = p.TryGetProperty("rootFolder", out var root) && root.ValueKind == JsonValueKind.String ? root.GetString() : null;
                }

                return new { subscriptions = new[] { "file/saved", "workspace/folderChanged" } };

            case "shutdown":
                return null;

            case "command/execute":
                if (Str(p, "command") == "todo.refresh")
                {
                    Refresh();
                    Status();
                    PushView();
                }

                return null;

            case "view/open":
                lock (Lock)
                {
                    _viewOpen = true;
                    if (!_scanned)
                    {
                        ScanNow();
                    }

                    return BuildView();
                }

            case "view/event":
                return OnViewEvent(Str(p, "element"), Str(p, "kind"), p.TryGetProperty("value", out var value) ? value : default);

            default:
                throw new RpcException(RpcException.MethodNotFound, $"TODO не знает метод «{method}»");
        }
    }

    private static string? _root;

    private static void OnNotification(string method, JsonElement p)
    {
        switch (method)
        {
            case "exit":
                Environment.Exit(0);
                break;
            case "view/close":
                lock (Lock)
                {
                    _viewOpen = false;
                }

                break;
            case "file/saved":
                if (Str(p, "path") is { } path)
                {
                    bool changed;
                    lock (Lock)
                    {
                        changed = _scanned && Scanner.Rescan(path);
                    }

                    if (changed)
                    {
                        PushView();
                    }
                }

                break;
            case "workspace/folderChanged":
                lock (Lock)
                {
                    _root = Str(p, "rootFolder");
                    _scanned = false;
                    if (_viewOpen)
                    {
                        ScanNow();
                    }
                }

                PushView();
                break;
        }
    }

    private static object? OnViewEvent(string? element, string? kind, JsonElement value)
    {
        switch (element, kind)
        {
            case ("refresh", "click"):
                Refresh();
                Status();
                lock (Lock)
                {
                    return new { content = BuildView() };
                }

            case ("filter", "submit"):
                lock (Lock)
                {
                    _filter = value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? "" : "";
                    return new { content = BuildView() };
                }

            case (TreeId, "select"):
                // Rows of marks have ids "<path>|<line>|<character>"; file rows are just paths (the IDE opens and closes them).
                if (value.ValueKind == JsonValueKind.String && value.GetString()!.Split('|') is [var path, var line, var character])
                {
                    _ = _ide.RequestAsync("editor/openFile", new { path, line = int.Parse(line), character = int.Parse(character) });
                }

                return null;

            default:
                return null;
        }
    }

    private static void Refresh()
    {
        lock (Lock)
        {
            ScanNow();
        }
    }

    private static void ScanNow()
    {
        var clock = Stopwatch.StartNew();
        Scanner.ScanAll(_root);
        _scanMs = clock.ElapsedMilliseconds;
        _scanned = true;
    }

    private static void Status() => _ide.Notify("window/status", new { text = $"TODO: найдено {Scanner.Count} за {_scanMs} мс" });

    /// <summary>Sends the tab again if it is open (after a save or a new folder).</summary>
    private static void PushView()
    {
        object content;
        lock (Lock)
        {
            if (!_viewOpen)
            {
                return;
            }

            content = BuildView();
        }

        _ide.Notify("view/update", new { view = ViewId, content });
    }

    /// <summary>The tab: filter, refresh, how many, and a tree of files with their marks.</summary>
    private static object BuildView()
    {
        var header = new List<object>
        {
            new { type = "input", id = "filter", placeholder = "Фильтр: текст или TODO / FIXME / HACK, Enter", value = _filter },
        };

        if (_root is null)
        {
            header.Add(new { type = "text", style = "caption", text = "Откройте папку проекта — здесь появятся TODO, FIXME и HACK из её файлов." });
            return new { type = "stack", children = header };
        }

        var items = Scanner.Items.Where(Matches).ToList();
        var files = items.GroupBy(i => i.Path).ToList();
        header.Add(new
        {
            type = "stack",
            direction = "horizontal",
            children = new object[]
            {
                new { type = "button", id = "refresh", label = "Обновить" },
                new { type = "text", style = "caption", text = Summary(items.Count, files.Count) },
            },
        });

        var nodes = files.Select(file => new
        {
            id = file.Key,
            label = Path.GetFileName(file.Key),
            description = Relative(Path.GetDirectoryName(file.Key)!),
            tooltip = file.Key,
            expanded = true,
            children = file.Select(i => new
            {
                id = $"{i.Path}|{i.Line}|{i.Character}",
                badge = i.Kind,
                label = i.Text.Length > 0 ? i.Text : "(без текста)",
                description = $"строка {i.Line + 1}",
                tooltip = $"{Relative(i.Path)}:{i.Line + 1}",
            }).ToList(),
        }).ToList();

        header.Add(new { type = "tree", id = TreeId, nodes });
        return new { type = "stack", children = header };
    }

    private static bool Matches(TodoItem item)
    {
        if (_filter.Length == 0)
        {
            return true;
        }

        return string.Equals(item.Kind, _filter, StringComparison.OrdinalIgnoreCase)
               || item.Text.Contains(_filter, StringComparison.OrdinalIgnoreCase)
               || Path.GetFileName(item.Path).Contains(_filter, StringComparison.OrdinalIgnoreCase);
    }

    private static string Summary(int items, int files) =>
        items == 0
            ? (_filter.Length > 0 ? "ничего не найдено по фильтру" : "ничего не найдено")
            : $"{items} в {files} {Plural(files, "файле", "файлах", "файлах")} · {_scanMs} мс";

    private static string Plural(int n, string one, string few, string many) =>
        (n % 10 == 1 && n % 100 != 11) ? one : (n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14) ? few : many;

    private static string Relative(string path) =>
        _root is null ? path : Path.GetRelativePath(_root, path) is "." ? "" : Path.GetRelativePath(_root, path);

    private static string? Str(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
