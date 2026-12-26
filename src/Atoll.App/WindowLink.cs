using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Settings;
using Atoll.Core.Windows;

namespace Atoll.App;

/// <summary>What one window tells another: <see cref="Kind"/> and, for "open", the paths.</summary>
internal sealed record WindowMessage(string Kind, IReadOnlyList<string> Paths)
{
    /// <summary>Open the paths (none: nothing) and come to the front.</summary>
    public const string Open = "open";

    /// <summary>Plugins or tools were installed or removed: look at the folders again.</summary>
    public const string Refresh = "refresh";

    /// <summary>All windows are about to close: ask about unsaved files, answer "ready" or "cancel", then wait for "close".</summary>
    public const string Prepare = "prepare";
}

/// <summary>
/// The windows of the IDE among themselves. Each is a process of its own; which ones are open is in the data folder
/// (<see cref="OpenWindows"/>), and each listens on a named pipe. Only the current user can connect
/// (<see cref="PipeOptions.CurrentUserOnly"/>). The names have the data folder in them, so a test profile
/// (ATOLL_DATA_DIR) keeps to itself.
/// </summary>
internal static class WindowLink
{
    public const string Ready = "ready", Cancel = "cancel", Close = "close", Stay = "stay";

    private const string NewWindow = "--new-window", Backups = "--backups=";

    private static readonly CancellationTokenSource Listening = new();
    private static readonly Queue<WindowMessage> Waiting = new();
    private static Action<WindowMessage>? _receive;
    private static Func<Task<bool>>? _prepare;
    private static Action<bool>? _finish;

    public static OpenWindows Windows { get; } = new(Path.Combine(SettingsStore.Folder, "windows"));

    /// <summary>What this process was started to be.</summary>
    public static StartPlan Plan { get; private set; } = new() { Opens = true, IsFirst = true, AsLastTime = true };

    /// <summary>The environment the IDE was started with: another window must not inherit this one's PATH and proxy.</summary>
    public static System.Collections.IDictionary? CleanEnvironment { get; set; }

    private static string Prefix => "atoll-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SettingsStore.Folder.ToLowerInvariant())), 0, 8).ToLowerInvariant();

    private static string PipeOf(WindowInfo window) => Prefix + "-" + window.Id;

    // ---------- Starting ----------

    /// <summary>
    /// Decides what this start is: a window, or only a message to those that are open (then false: the process ends).
    /// <paramref name="load"/> reads the settings and tells the project of the window, while other starts wait.
    /// </summary>
    public static bool Start(string[] args, IEnumerable<string> paths, Func<StartPlan, string?> load)
    {
        var all = paths.ToList();
        var request = new StartRequest(
            all.Where(Directory.Exists).ToList(),
            all.Where(p => !Directory.Exists(p)).ToList(),
            args.Contains(NewWindow),
            args.FirstOrDefault(a => a.StartsWith(Backups, StringComparison.Ordinal))?[Backups.Length..]);

        using var turn = Windows.TakeTurn(); // null after a long wait: rather go on than do nothing
        var open = Windows.Others();
        if (open.Count == 0 && HandToOldVersion(all))
        {
            return false;
        }

        var plan = StartPlan.Decide(request, open, Windows.Crashed(), open.Count == 0 ? Windows.TakeRemembered() : [], Directory.Exists);
        foreach (var (window, given) in plan.Send)
        {
            if (!Tell(window, new WindowMessage(WindowMessage.Open, given)) && (given.Count > 0 || window.Folder is not null))
            {
                // It is just closing: what was meant for it opens here.
                var folder = given.Count == 0 ? window.Folder : given.FirstOrDefault(Directory.Exists);
                plan = plan with { Opens = true, Folder = plan.Folder ?? folder, Files = plan.Files.Concat(given.Where(p => p != folder)).ToList() };
            }
        }

        Plan = plan;
        if (!plan.Opens)
        {
            return false;
        }

        Windows.Register(load(plan));
        foreach (var crashed in plan.Settled)
        {
            Windows.Forget(crashed);
        }

        _ = Task.Run(() => ListenAsync(Prefix + "-" + Windows.Mine!.Id, Listening.Token));
        return true;
    }

    /// <summary>
    /// Atoll 0.9.0 and older had one window and overwrote settings.json: while one is running with this data folder,
    /// it takes the paths, as it did from its own later starts.
    /// </summary>
    private static bool HandToOldVersion(IReadOnlyList<string> paths)
    {
        if (!Mutex.TryOpenExisting(@"Local\" + Prefix, out var old))
        {
            return false;
        }

        old.Dispose();
        try
        {
            using var client = new NamedPipeClientStream(".", Prefix, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(5000);
            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            foreach (var path in paths)
            {
                writer.WriteLine(path);
            }

            writer.WriteLine(); // end of the list
            writer.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Starts one more window. It decides by itself: a folder open somewhere already only comes to the front.</summary>
    public static void Open(WindowToStart window)
    {
        if (Environment.ProcessPath is not { } program)
        {
            return;
        }

        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        start.ArgumentList.Add(NewWindow);
        if (window.Backups is { } backups)
        {
            start.ArgumentList.Add(Backups + backups);
        }

        if (window.Folder is { } folder)
        {
            start.ArgumentList.Add(folder);
        }

        if (CleanEnvironment is { } environment)
        {
            Program.UseEnvironment(start, environment);
        }

        Process.Start(start)?.Dispose();
    }

    // ---------- Listening ----------

    /// <summary>The window is ready; what came while it was starting is handed over first. The functions are called on other threads.</summary>
    /// <param name="prepare">Asks about unsaved files; true: may be closed.</param>
    /// <param name="finish">After a "ready": true — close now, false — everything stays.</param>
    public static void Attach(Action<WindowMessage> receive, Func<Task<bool>> prepare, Action<bool> finish)
    {
        lock (Waiting)
        {
            (_receive, _prepare, _finish) = (receive, prepare, finish);
            while (Waiting.TryDequeue(out var message))
            {
                receive(message);
            }
        }
    }

    /// <summary>This window is gone for the others.</summary>
    /// <param name="reopen">Windows is shutting down: the next start brings it back.</param>
    public static void End(bool reopen)
    {
        Listening.Cancel();
        Windows.Leave(reopen);
    }

    private static async Task ListenAsync(string name, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(cancel);
                _ = AnswerAsync(server, cancel); // on its own: closing all windows keeps the connection for long
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                server?.Dispose();
                await Task.Delay(200, CancellationToken.None);
            }
        }
    }

    private static async Task AnswerAsync(NamedPipeServerStream server, CancellationToken cancel)
    {
        await using var connection = server;
        try
        {
            using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
            await using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            if (await reader.ReadLineAsync(cancel) is not { Length: > 0 and < 100_000 } line || JsonSerializer.Deserialize<WindowMessage>(line) is not { } message)
            {
                return;
            }

            if (message.Kind != WindowMessage.Prepare)
            {
                lock (Waiting)
                {
                    if (_receive is { } receive)
                    {
                        receive(message);
                    }
                    else
                    {
                        Waiting.Enqueue(message);
                    }
                }

                await writer.WriteLineAsync(Ready);
                return;
            }

            // Still starting: nothing is edited yet, but the session is only half back.
            if (_prepare is not { } prepare || !await prepare())
            {
                await writer.WriteLineAsync(Cancel);
                return;
            }

            var close = false;
            try
            {
                await writer.WriteLineAsync(Ready);
                close = await reader.ReadLineAsync(cancel) == Close; // null: the window that asked is gone
            }
            finally
            {
                _finish?.Invoke(close);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException or ObjectDisposedException)
        {
            // The other side went away.
        }
    }

    // ---------- Telling ----------

    /// <summary>Sends a message; false when the window does not take it (it is closing).</summary>
    public static bool Tell(WindowInfo window, WindowMessage message)
    {
        // Windows lets only the program the user works with bring a window up: this one hands the right over.
        if (message.Kind == WindowMessage.Open && OperatingSystem.IsWindows())
        {
            AllowSetForegroundWindow(window.ProcessId);
        }

        try
        {
            // On the thread pool: the caller may be the UI thread, which must not be waited for by its own continuations.
            return Task.Run(async () =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await using var client = await ConnectAsync(window, message, timeout.Token);
                using var reader = new StreamReader(client, Encoding.UTF8);
                return await reader.ReadLineAsync(timeout.Token) == Ready;
            }).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    public static void TellAll(string kind) => _ = Task.Run(() =>
    {
        foreach (var window in Windows.Others())
        {
            Tell(window, new WindowMessage(kind, []));
        }
    });

    private static async Task<NamedPipeClientStream> ConnectAsync(WindowInfo window, WindowMessage message, CancellationToken cancel)
    {
        var client = new NamedPipeClientStream(".", PipeOf(window), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await client.ConnectAsync(3000, cancel);
            await client.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + "\n"), cancel);
            return client;
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Asks the other windows, one after another, whether they can close (each asks about its unsaved files), and closes
    /// them when all can. False: one of them stays, so all do.
    /// </summary>
    /// <param name="beforeClosing">All agreed: the last moment to note what was open.</param>
    public static async Task<bool> CloseOthersAsync(IReadOnlyList<WindowInfo> others, Action beforeClosing)
    {
        var asked = new List<(WindowInfo Window, NamedPipeClientStream Pipe)>();
        var close = false;
        try
        {
            foreach (var window in others)
            {
                NamedPipeClientStream pipe;
                try
                {
                    pipe = await ConnectAsync(window, new WindowMessage(WindowMessage.Prepare, []), CancellationToken.None);
                }
                catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
                {
                    if (IsRunning(window))
                    {
                        return false; // hung: its unsaved files are not known
                    }

                    continue;
                }

                asked.Add((window, pipe));
                if (await AnswerOfAsync(pipe) == Cancel)
                {
                    return false;
                }
            }

            beforeClosing();
            close = true;
        }
        finally
        {
            foreach (var (_, pipe) in asked)
            {
                try
                {
                    await pipe.WriteAsync(Encoding.UTF8.GetBytes((close ? Close : Stay) + "\n"));
                }
                catch (IOException)
                {
                    // It is gone, or said "cancel" and hung up.
                }
            }

            if (close)
            {
                // Until they end, their files are in use: an update could not replace them.
                await Task.WhenAll(asked.Select(a => EndOfAsync(a.Window)));
            }

            foreach (var (_, pipe) in asked)
            {
                await pipe.DisposeAsync();
            }
        }

        return true;
    }

    /// <summary>One line, read byte by byte: nothing of the connection is left in a reader's buffer. Null when the window is gone.</summary>
    private static async Task<string?> AnswerOfAsync(NamedPipeClientStream pipe)
    {
        var line = new StringBuilder();
        var one = new byte[1];
        try
        {
            while (await pipe.ReadAsync(one) == 1 && one[0] != '\n')
            {
                line.Append((char)one[0]);
            }
        }
        catch (IOException)
        {
            return null;
        }

        return line.Length == 0 ? null : line.ToString().TrimEnd('\r');
    }

    private static bool IsRunning(WindowInfo window) => Windows.Others().Any(w => w.Id == window.Id);

    private static async Task EndOfAsync(WindowInfo window)
    {
        try
        {
            using var process = Process.GetProcessById(window.ProcessId);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            // Gone already, or too slow.
        }
    }
}
