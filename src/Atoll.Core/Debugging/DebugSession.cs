using System;
using System.Collections.Generic;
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
/// </summary>
public sealed class DebugSession : IAsyncDisposable
{
    private readonly DapClient _client;
    private readonly BreakpointStore _breakpoints;
    private readonly object _gate = new();
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _attached;
    private bool _configured;
    private int _version; // bumped on every state change: a stack read for an old stop is dropped

    public DebugSession(DapClient client, BreakpointStore breakpoints, string name)
    {
        _client = client;
        _breakpoints = breakpoints;
        Name = name;

        client.Stopped += e => _ = OnStoppedAsync(e);
        client.Continued += OnContinued;
        client.Output += e => Output?.Invoke(e);
        client.BreakpointChanged += e => _breakpoints.ApplyEvent(e.Breakpoint);
        client.ProgramExited += code => ExitCode = code;
        client.Terminated += restart => _ = StopAsync();
        client.AdapterExited += () => End();
        breakpoints.Changed += OnBreakpointsChanged;
    }

    /// <summary>What the session is called (the configuration's name).</summary>
    public string Name { get; }

    public DapClient Client => _client;

    public DebugState State { get; private set; } = DebugState.Starting;

    /// <summary>Why the program stopped, while <see cref="State"/> is Stopped.</summary>
    public DapStoppedEvent? StopEvent { get; private set; }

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

    /// <summary>The adapter's exception filters the IDE offers to switch.</summary>
    public IEnumerable<DapExceptionFilter> OfferedExceptionFilters =>
        _client.Capabilities.ExceptionBreakpointFilters.Where(f => !HiddenExceptionFilters.Contains(f.Filter, StringComparer.Ordinal));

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
                await SendBreakpointsAsync(file, cancellationToken);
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
            await Report(() => _client.SetExceptionBreakpointsAsync(filters));
        }
    }

    public Task ContinueAsync() => StepAsync(t => _client.ContinueAsync(t));

    public Task StepOverAsync() => StepAsync(t => _client.NextAsync(t));

    public Task StepInAsync() => StepAsync(t => _client.StepInAsync(t));

    public Task StepOutAsync() => StepAsync(t => _client.StepOutAsync(t));

    public async Task PauseAsync()
    {
        if (State != DebugState.Running)
        {
            return;
        }

        var thread = ThreadId ?? (await SafeThreadsAsync()).FirstOrDefault()?.Id;
        if (thread is { } id)
        {
            await Report(() => _client.PauseAsync(id));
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

        if (!_client.Connection.HasExited)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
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

    private async Task StepAsync(Func<int, Task> step)
    {
        int thread;
        lock (_gate)
        {
            if (State != DebugState.Stopped || ThreadId is not { } id)
            {
                return;
            }

            thread = id;
            // Running until the adapter says otherwise: not every adapter sends "continued" for our own requests.
            State = DebugState.Running;
            StopEvent = null;
            Frames = Array.Empty<DapStackFrame>();
            CurrentFrame = null;
            _version++;
        }

        Changed?.Invoke();
        await Report(() => step(thread));
    }

    private async Task OnStoppedAsync(DapStoppedEvent e)
    {
        int version;
        lock (_gate)
        {
            if (State == DebugState.Ended)
            {
                return;
            }

            State = DebugState.Stopped;
            StopEvent = e;
            ThreadId = e.ThreadId ?? ThreadId;
            Frames = Array.Empty<DapStackFrame>();
            CurrentFrame = null;
            version = ++_version;
        }

        var thread = ThreadId ?? (await SafeThreadsAsync()).FirstOrDefault()?.Id;
        IReadOnlyList<DapStackFrame> frames = Array.Empty<DapStackFrame>();
        if (thread is { } id)
        {
            try
            {
                (frames, _) = await _client.StackTraceAsync(id);
            }
            catch (DapException ex)
            {
                Problem?.Invoke(ex.Message);
            }
        }

        lock (_gate)
        {
            if (version != _version)
            {
                return; // it ran on (or stopped again) meanwhile
            }

            ThreadId = thread;
            Frames = frames;
            CurrentFrame = frames.FirstOrDefault(f => f.Source?.Path is { Length: > 0 }) ?? frames.FirstOrDefault();
        }

        Changed?.Invoke();
    }

    private void OnContinued(DapContinuedEvent e)
    {
        lock (_gate)
        {
            if (State != DebugState.Stopped || (!e.AllThreadsContinued && e.ThreadId != ThreadId))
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

        _ = SendBreakpointsAsync(path, CancellationToken.None);
    }

    private async Task SendBreakpointsAsync(string path, CancellationToken cancellationToken)
    {
        var enabled = _breakpoints.For(path).Where(b => b.Enabled).ToList();
        var sent = enabled.Select(b => b.Line).ToList();
        try
        {
            var answer = await _client.SetBreakpointsAsync(path, enabled.Select(b => new DapSourceBreakpoint
            {
                Line = b.Line,
                Condition = NullIfEmpty(b.Condition),
                HitCondition = NullIfEmpty(b.HitCondition),
                LogMessage = NullIfEmpty(b.LogMessage),
            }).ToList(), cancellationToken);
            _breakpoints.ApplyAnswer(path, sent, answer);
        }
        catch (DapException ex) when (!ex.AdapterStopped)
        {
            Problem?.Invoke(L.T("debug.breakpointsNotSet", "Breakpoints of {0} were not set: {1}", System.IO.Path.GetFileName(path), ex.Message));
        }
    }

    private async Task<IReadOnlyList<DapThread>> SafeThreadsAsync()
    {
        try
        {
            return await _client.ThreadsAsync();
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
