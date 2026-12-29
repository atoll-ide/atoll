using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;

namespace Atoll.Core.Debugging;

public enum DebugState
{
    /// <summary>The adapter is starting the program.</summary>
    Starting,

    /// <summary>The program runs.</summary>
    Running,

    /// <summary>The program stopped (breakpoint, step, exception, pause): frames can be read.</summary>
    Stopped,

    /// <summary>The session is over; the adapter is gone or going.</summary>
    Ended,
}

/// <summary>
/// One debugging session over a <see cref="DapClient"/>, without UI: starts the program, keeps the
/// breakpoints of a <see cref="BreakpointStore"/> in step with the debugger, and follows the program's
/// state (running, stopped where, ended). Events come on a background thread; the window marshals them.
/// An adapter may ask for child sessions ("startDebugging", js-debug debugs the program itself in one): each is
/// another connection to the same adapter, gets the breakpoints too, and the stop, steps and variables go
/// through the connection where the program stopped (<see cref="Client"/>).
/// </summary>
public sealed class DebugSession : IAsyncDisposable
{
    private readonly DapClient _client; // the root connection: starts the program, ends the session
    private readonly BreakpointStore _breakpoints;
    private readonly Func<CancellationToken, Task<DapConnection>>? _connectChild;
    private readonly List<DapClient> _children = new();
    private readonly HashSet<DapClient> _ready = new(); // children configured: breakpoint changes go to them
    private readonly CancellationTokenSource _closing = new();
    private DapClient? _focus; // where the program stopped last, or the newest child
    private readonly List<(DapClient Client, DapStoppedEvent Stop)> _waiting = new(); // stops of other processes, shown one after another
    private readonly object _gate = new();
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _attached;
    private volatile bool _terminated; // the adapter said the program is gone: nothing left to wait for
    private bool _configured;
    private int _version; // bumped on every state change: a stack read for an old stop is dropped

    /// <param name="connectChild">Opens another connection to the adapter for a child session it asks for; null: the IDE
    /// does not offer child sessions.</param>
    public DebugSession(DapClient client, BreakpointStore breakpoints, string name,
        Func<CancellationToken, Task<DapConnection>>? connectChild = null)
    {
        _client = client;
        _breakpoints = breakpoints;
        _connectChild = connectChild;
        Name = name;

        Wire(client, isRoot: true);
        breakpoints.Changed += OnBreakpointsChanged;
    }

    /// <summary>What the session is called (the configuration's name).</summary>
    public string Name { get; }

    /// <summary>The connection to ask about the program: where it stopped (a child session's), else the root.</summary>
    public DapClient Client => _focus ?? _client;

    /// <summary>The connection the session started with (its adapter process, its capabilities).</summary>
    public DapClient RootClient => _client;

    public DebugState State { get; private set; } = DebugState.Starting;

    /// <summary>Why the program stopped, while <see cref="State"/> is Stopped.</summary>
    public DapStoppedEvent? StopEvent { get; private set; }

    /// <summary>When it stopped on an exception: one line about it ("Error: cannot parse"), or null.</summary>
    public string? ExceptionText { get; private set; }

    /// <summary>The thread the IDE shows (the one that stopped).</summary>
    public int? ThreadId { get; private set; }

    /// <summary>The stopped thread's frames, top first; empty while running.</summary>
    public IReadOnlyList<DapStackFrame> Frames { get; private set; } = Array.Empty<DapStackFrame>();

    /// <summary>The frame the IDE shows: the top frame with a file, unless the user picked another.</summary>
    public DapStackFrame? CurrentFrame { get; private set; }

    /// <summary>The exception filters set (ids from the adapter's capabilities): where the program stops on exceptions.</summary>
    public IReadOnlyList<string> ExceptionFilters { get; private set; } = Array.Empty<string>();

    /// <summary>Exception filters of the adapter the IDE does not offer (<see cref="DebuggerContribution.HiddenExceptionFilters"/>).</summary>
    public IReadOnlyCollection<string> HiddenExceptionFilters { get; init; } = Array.Empty<string>();

    /// <summary>The plugin's labels for exception filters (<see cref="DebuggerContribution.ExceptionFilterLabels"/>).</summary>
    public IReadOnlyDictionary<string, string> ExceptionFilterLabels { get; init; } = new Dictionary<string, string>();

    /// <summary>The adapter's exception filters the IDE offers to switch, with the plugin's labels.</summary>
    public IEnumerable<DapExceptionFilter> OfferedExceptionFilters =>
        _client.Capabilities.ExceptionBreakpointFilters
            .Where(f => !HiddenExceptionFilters.Contains(f.Filter, StringComparer.Ordinal))
            .Select(f => ExceptionFilterLabels.TryGetValue(f.Filter, out var label) && label.Length > 0
                ? new DapExceptionFilter { Filter = f.Filter, Label = label, Description = f.Description, Default = f.Default, SupportsCondition = f.SupportsCondition }
                : f);

    /// <summary>The program's exit code, once it exited.</summary>
    public int? ExitCode { get; private set; }

    /// <summary>The state, the stop or the frames changed. Background thread.</summary>
    public event Action? Changed;

    /// <summary>Text from the program and the debugger. Background thread.</summary>
    public event Action<DapOutputEvent>? Output;

    /// <summary>Something went wrong that the user should see (a breakpoint not sent, a step refused). Background thread.</summary>
    public event Action<string>? Problem;

    /// <summary>Completes when the session has ended.</summary>
    public Task Ended => _ended.Task;

    /// <summary>
    /// Initializes the adapter and starts the program: breakpoints of every file and the exception filters
    /// go in before "configurationDone", so the program cannot run past them.
    /// </summary>
    /// <param name="adapterType">The debugger's type ("debugpy").</param>
    /// <param name="exceptionFilters">Exception filters to set; null: the adapter's defaults.</param>
    public async Task StartAsync(string adapterType, string request, JsonObject configuration, TimeSpan timeout,
        IReadOnlyList<string>? exceptionFilters = null, CancellationToken cancellationToken = default)
    {
        _attached = request == "attach";
        await _client.InitializeAsync(adapterType, L.Language, cancellationToken);
        await _client.StartAsync(request, configuration, async () =>
        {
            foreach (var file in _breakpoints.Files)
            {
                await SendBreakpointsAsync(_client, file, cancellationToken);
            }

            // Saved filters the adapter does not know any more are dropped.
            var known = OfferedExceptionFilters.ToList();
            var filters = exceptionFilters?.Where(f => known.Any(k => k.Filter == f)).ToList()
                          ?? known.Where(f => f.Default).Select(f => f.Filter).ToList();
            ExceptionFilters = filters;
            if (filters.Count > 0 || known.Count > 0)
            {
                await _client.SetExceptionBreakpointsAsync(filters, cancellationToken);
            }

            _configured = true;
        }, timeout, cancellationToken);

        lock (_gate)
        {
            if (State == DebugState.Starting)
            {
                State = DebugState.Running;
                _version++;
            }
        }

        Changed?.Invoke();
    }

    /// <summary>Changes where the program stops on exceptions; during a session it applies at once.</summary>
    public async Task SetExceptionFiltersAsync(IReadOnlyList<string> filters)
    {
        ExceptionFilters = filters;
        if (_configured && State != DebugState.Ended)
        {
            foreach (var client in ReadyClients())
            {
                await Report(() => client.SetExceptionBreakpointsAsync(filters));
            }
        }
    }

    public Task ContinueAsync() => StepAsync((c, t) => c.ContinueAsync(t), TimeSpan.Zero);

    public Task StepOverAsync() => StepAsync((c, t) => c.NextAsync(t), StepPatience);

    public Task StepInAsync() => StepAsync((c, t) => c.StepInAsync(t), StepPatience);

    public Task StepOutAsync() => StepAsync((c, t) => c.StepOutAsync(t), StepPatience);

    /// <summary>
    /// How long a step may take before another process's waiting stop is shown instead: a step usually stops again at
    /// once and must not jump to the other process, but one that runs on must not hide it.
    /// </summary>
    private static readonly TimeSpan StepPatience = TimeSpan.FromMilliseconds(700);

    public async Task PauseAsync()
    {
        if (State != DebugState.Running)
        {
            return;
        }

        var client = Client;
        var thread = ThreadId ?? (await SafeThreadsAsync(client)).FirstOrDefault()?.Id;
        if (thread is { } id)
        {
            await Report(() => client.PauseAsync(id));
        }
    }

    /// <summary>Shows another frame of the stopped thread (from the call stack).</summary>
    public void SelectFrame(DapStackFrame frame)
    {
        lock (_gate)
        {
            if (State != DebugState.Stopped || !Frames.Contains(frame))
            {
                return;
            }

            CurrentFrame = frame;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Ends the session: a launched program is ended (gracefully with "terminate" when the adapter can,
    /// then "disconnect"), an attached one is left running. Then the adapter is stopped.
    /// </summary>
    public async Task StopAsync()
    {
        lock (_gate)
        {
            if (State == DebugState.Ended)
            {
                return;
            }
        }

        _closing.Cancel(); // no new children
        List<DapClient> children;
        lock (_gate)
        {
            children = _children.ToList();
        }

        await Task.WhenAll(children.Select(async child =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                await child.DisconnectAsync(terminateDebuggee: !_attached, timeout.Token);
            }
            catch (Exception ex) when (ex is DapException or OperationCanceledException)
            {
            }

            child.Dispose();
        }));

        if (!_client.Connection.HasExited)
        {
            // js-debug does not answer once the browser was closed by hand: then only a moment, not the whole wait.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_terminated ? 0.5 : 3));
            try
            {
                await _client.DisconnectAsync(terminateDebuggee: !_attached, timeout.Token);
            }
            catch (Exception ex) when (ex is DapException or OperationCanceledException)
            {
                // it is going away anyway
            }

            await _client.Connection.StopAsync(TimeSpan.FromSeconds(2));
        }

        End();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _client.Dispose();
    }

    /// <param name="patience">How long to wait for the next stop here before a waiting one of another process is shown.</param>
    private async Task StepAsync(Func<DapClient, int, Task> step, TimeSpan patience)
    {
        int thread;
        int version;
        DapClient client;
        DapStoppedEvent? stop;
        lock (_gate)
        {
            if (State != DebugState.Stopped || ThreadId is not { } id)
            {
                return;
            }

            thread = id;
            client = Client;
            stop = StopEvent;
            // Running until the adapter says otherwise: not every adapter sends "continued" for our own requests.
            State = DebugState.Running;
            StopEvent = null;
            Frames = Array.Empty<DapStackFrame>();
            CurrentFrame = null;
            version = ++_version;
        }

        Changed?.Invoke();
        try
        {
            await step(client, thread);
            _ = ShowWaitingStopAsync(patience);
        }
        catch (DapException ex) when (!ex.AdapterStopped)
        {
            // Refused: the program is still where it stopped — show that stop again instead of "running" forever.
            Problem?.Invoke(ex.Message);
            bool unchanged;
            lock (_gate)
            {
                unchanged = version == _version && State == DebugState.Running;
            }

            if (unchanged && stop is not null)
            {
                await OnStoppedAsync(client, stop);
            }
        }
    }

    /// <summary>Shows the stop of another process that came while this one was looked at, unless the program stopped again.</summary>
    private async Task ShowWaitingStopAsync(TimeSpan patience)
    {
        if (patience > TimeSpan.Zero)
        {
            await Task.Delay(patience);
        }

        (DapClient Client, DapStoppedEvent Stop) next;
        lock (_gate)
        {
            if (State != DebugState.Running || _waiting.Count == 0)
            {
                return;
            }

            next = _waiting[0];
            _waiting.RemoveAt(0);
        }

        await OnStoppedAsync(next.Client, next.Stop);
    }

    private void Wire(DapClient client, bool isRoot)
    {
        client.Stopped += e => _ = OnStoppedAsync(client, e);
        client.Continued += e => OnContinued(client, e);
        client.Output += e => Output?.Invoke(e);
        client.BreakpointChanged += e => _breakpoints.ApplyEvent(e.Breakpoint, client);
        client.ProgramExited += code => ExitCode = code;
        if (isRoot)
        {
            client.Terminated += restart =>
            {
                _terminated = true;
                _ = StopAsync();
            };
            client.AdapterExited += () => End();
        }
        else
        {
            client.Terminated += restart => OnChildEnded(client);
            client.AdapterExited += () => OnChildEnded(client);
        }

        if (_connectChild is not null)
        {
            client.StartDebugging = (request, configuration) => _ = StartChildAsync(request, configuration);
        }
    }

    /// <summary>A child session the adapter asked for: a new connection, configured like the root, then started.</summary>
    private async Task StartChildAsync(string request, JsonObject configuration)
    {
        if (_connectChild is null || _closing.IsCancellationRequested)
        {
            return;
        }

        DapClient child;
        try
        {
            child = new DapClient(await _connectChild(_closing.Token)) { RunInTerminal = _client.RunInTerminal };
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException)
        {
            if (!_closing.IsCancellationRequested)
            {
                Problem?.Invoke(L.T("debug.childNotStarted", "The debugger's child session did not start: {0}", ex.Message));
            }

            return;
        }

        lock (_gate)
        {
            if (State == DebugState.Ended)
            {
                child.Dispose();
                return;
            }

            _children.Add(child);
            if (State != DebugState.Stopped)
            {
                _focus = child; // the program runs there; one stopped elsewhere stays on screen, and steps go to it
            }
        }

        Wire(child, isRoot: false);
        try
        {
            var type = (string?)configuration["type"] ?? "";
            await child.InitializeAsync(type, L.Language, _closing.Token);
            await child.StartAsync(request, configuration, async () =>
            {
                foreach (var file in _breakpoints.Files)
                {
                    await SendBreakpointsAsync(child, file, _closing.Token);
                }

                if (ExceptionFilters.Count > 0 || OfferedExceptionFilters.Any())
                {
                    await child.SetExceptionBreakpointsAsync(ExceptionFilters, _closing.Token);
                }

                lock (_gate)
                {
                    _ready.Add(child);
                }
            }, TimeSpan.FromSeconds(30), _closing.Token);
        }
        catch (Exception ex) when (ex is DapException or OperationCanceledException or IOException)
        {
            if (!_closing.IsCancellationRequested && ex is DapException { AdapterStopped: false })
            {
                Problem?.Invoke(L.T("debug.childNotStarted", "The debugger's child session did not start: {0}", ex.Message));
            }

            OnChildEnded(child);
        }
    }

    private void OnChildEnded(DapClient child)
    {
        lock (_gate)
        {
            if (!_children.Remove(child))
            {
                return;
            }

            _ready.Remove(child);
            _waiting.RemoveAll(w => ReferenceEquals(w.Client, child));
            if (ReferenceEquals(_focus, child))
            {
                _focus = _children.LastOrDefault();
                if (State == DebugState.Stopped)
                {
                    State = DebugState.Running; // what stopped is gone
                    StopEvent = null;
                    Frames = Array.Empty<DapStackFrame>();
                    CurrentFrame = null;
                    ThreadId = null;
                    _version++;
                }
            }
        }

        child.Dispose();
        _breakpoints.ForgetSource(child);
        Changed?.Invoke();
        _ = ShowWaitingStopAsync(TimeSpan.Zero);
    }

    /// <summary>
    /// Where breakpoint changes go: the child sessions once there are any (the program is there; js-debug's root
    /// only keeps them for children to come, and its "not verified yet" answer would hide the child's), else the root.
    /// </summary>
    private List<DapClient> BreakpointClients()
    {
        lock (_gate)
        {
            return _ready.Count > 0 ? [.. _ready] : [_client];
        }
    }

    private List<DapClient> ReadyClients()
    {
        lock (_gate)
        {
            return [_client, .. _ready];
        }
    }

    private async Task OnStoppedAsync(DapClient client, DapStoppedEvent e)
    {
        int version;
        lock (_gate)
        {
            if (State == DebugState.Ended || (!ReferenceEquals(client, _client) && !_children.Contains(client)))
            {
                return;
            }

            if (State == DebugState.Stopped && !ReferenceEquals(Client, client))
            {
                // Another process of the program stopped too: it waits its turn, the one on screen stays.
                _waiting.RemoveAll(w => ReferenceEquals(w.Client, client));
                _waiting.Add((client, e));
                return;
            }

            if (!ReferenceEquals(_focus ?? _client, client))
            {
                ThreadId = null; // another connection's threads
            }

            _focus = ReferenceEquals(client, _client) ? null : client;
            State = DebugState.Stopped;
            StopEvent = e;
            ExceptionText = null;
            ThreadId = e.ThreadId ?? ThreadId;
            Frames = Array.Empty<DapStackFrame>();
            CurrentFrame = null;
            version = ++_version;
        }

        if (e.Reason == "breakpoint" && e.HitBreakpointIds is { Count: > 0 } hit)
        {
            _breakpoints.MarkHit(hit, client);
        }

        var thread = ThreadId ?? (await SafeThreadsAsync(client)).FirstOrDefault()?.Id;
        IReadOnlyList<DapStackFrame> frames = Array.Empty<DapStackFrame>();
        if (thread is { } id)
        {
            try
            {
                (frames, _) = await client.StackTraceAsync(id);
            }
            catch (DapException ex)
            {
                Problem?.Invoke(ex.Message);
            }
        }

        // The stopped event often says only "exception" (js-debug: "Paused on exception"); the message is asked for.
        string? exception = e.Text is { Length: > 0 } said ? said : null;
        if (e.Reason == "exception" && thread is { } stoppedThread && client.Capabilities.SupportsExceptionInfoRequest)
        {
            try
            {
                exception = (await client.ExceptionInfoAsync(stoppedThread)).Summary() ?? exception;
            }
            catch (Exception ex) when (ex is DapException or IOException or System.Text.Json.JsonException)
            {
                // the description from the event stays
            }
        }

        lock (_gate)
        {
            if (version != _version)
            {
                return; // it ran on (or stopped again) meanwhile
            }

            ExceptionText = e.Reason == "exception" ? exception ?? e.Description : null;
            ThreadId = thread;
            Frames = frames;
            CurrentFrame = FrameToShow(frames);
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// The frame to show on a stop: the first whose file is on disk — a throw stops inside the runtime
    /// (lldb-dap: "throw.exe`__cxa_throw", a path that is no file) — else the first with a path, else the top one.
    /// </summary>
    public static DapStackFrame? FrameToShow(IReadOnlyList<DapStackFrame> frames) =>
        frames.FirstOrDefault(f => f.Source?.Path is { Length: > 0 } path && IsFile(path))
        ?? frames.FirstOrDefault(f => f.Source?.Path is { Length: > 0 })
        ?? frames.FirstOrDefault();

    private static bool IsFile(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path) && File.Exists(path);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private void OnContinued(DapClient client, DapContinuedEvent e)
    {
        lock (_gate)
        {
            _waiting.RemoveAll(w => ReferenceEquals(w.Client, client));
            if (State != DebugState.Stopped || !ReferenceEquals(client, Client) || (!e.AllThreadsContinued && e.ThreadId != ThreadId))
            {
                return;
            }

            State = DebugState.Running;
            StopEvent = null;
            Frames = Array.Empty<DapStackFrame>();
            CurrentFrame = null;
            _version++;
        }

        Changed?.Invoke();
    }

    private void OnBreakpointsChanged(string path)
    {
        if (!_configured || State == DebugState.Ended)
        {
            return; // before configuration the start sends all of them
        }

        foreach (var client in BreakpointClients())
        {
            _ = SendBreakpointsAsync(client, path, CancellationToken.None);
        }
    }

    private async Task SendBreakpointsAsync(DapClient client, string path, CancellationToken cancellationToken)
    {
        var enabled = _breakpoints.For(path).Where(b => b.Enabled).ToList();
        var sent = enabled.Select(b => b.Line).ToList();
        try
        {
            var answer = await client.SetBreakpointsAsync(path, enabled.Select(b => new DapSourceBreakpoint
            {
                Line = b.Line,
                Condition = NullIfEmpty(b.Condition),
                HitCondition = NullIfEmpty(b.HitCondition),
                LogMessage = NullIfEmpty(b.LogMessage),
            }).ToList(), cancellationToken);
            _breakpoints.ApplyAnswer(path, sent, answer, client);
        }
        catch (OperationCanceledException)
        {
        }
        catch (DapException ex) when (!ex.AdapterStopped)
        {
            Problem?.Invoke(L.T("debug.breakpointsNotSet", "Breakpoints of {0} were not set: {1}", System.IO.Path.GetFileName(path), ex.Message));
        }
    }

    private static async Task<IReadOnlyList<DapThread>> SafeThreadsAsync(DapClient client)
    {
        try
        {
            return await client.ThreadsAsync();
        }
        catch (DapException)
        {
            return Array.Empty<DapThread>();
        }
    }

    private async Task Report(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (DapException ex) when (!ex.AdapterStopped)
        {
            Problem?.Invoke(ex.Message);
        }
    }

    private void End()
    {
        lock (_gate)
        {
            if (State == DebugState.Ended)
            {
                return;
            }

            State = DebugState.Ended;
            StopEvent = null;
            Frames = Array.Empty<DapStackFrame>();
            CurrentFrame = null;
            _version++;
        }

        _breakpoints.Changed -= OnBreakpointsChanged;
        _breakpoints.ForgetStates();
        Changed?.Invoke();
        _ended.TrySetResult();
    }

    private static string? NullIfEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;
}
