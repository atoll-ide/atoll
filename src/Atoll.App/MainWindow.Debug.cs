using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using Atoll.App.Editor;
using Atoll.App.Terminals;
using Atoll.Core.Debugging;
using Atoll.Core.Localization;
using Atoll.Core.Running;
using Atoll.Core.Terminal;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using Atoll.App.UI;
using Atoll.Core.Settings;

namespace Atoll.App;

/// <summary>
/// Debugging in the window: breakpoints in the margin (F9), F5 debugs the current file when its language
/// plugin declares a debugger (else it runs it, as Ctrl+F5 always does), the stepping buttons take the place
/// of ▶ while a session lasts, and the line the program stopped on is marked and shown.
/// Nothing of this is visible for a language without a debugger.
/// </summary>
public partial class MainWindow
{
    private const string DebugProfileId = ShellProfile.ProgramPrefix + "debug";
    private const string DebugTitlePrefix = "🐞 ";

    private readonly BreakpointStore _breakpoints = new();
    private DebugSession? _debug;
    private TerminalSession? _debugTerminal;
    private StackPanel? _debugBar;
    private DebugPanel? _debugPanel;
    private ISidePanel? _debugSlot;
    private Button? _continueButton;

    private bool IsDebugging => _debug is { State: not DebugState.Ended };

    private void InitDebug()
    {
        _breakpoints.Load(_settings.Breakpoints);
        _breakpoints.Changed += _ => Dispatcher.UIThread.Post(() =>
        {
            _settings.Breakpoints = _breakpoints.Snapshot();
            SettingsStore.Save(_settings);
            RedrawBreakpoints();
        });
        _breakpoints.StatesChanged += _ => Dispatcher.UIThread.Post(RedrawBreakpoints);

        Command("debug.start", L.T("command.debug.start", "Start Debugging / Continue"), "F5", () => _ = DebugOrContinueAsync());
        Command("debug.toggleBreakpoint", L.T("command.debug.toggleBreakpoint", "Toggle Breakpoint"), "F9", ToggleBreakpointAtCaret,
            when: () => CanDebug(_active?.FilePath));
        Command("debug.stepOver", L.T("command.debug.stepOver", "Debug: Step Over"), "F10", () => _ = _debug?.StepOverAsync(),
            when: () => _debug?.State == DebugState.Stopped);
        Command("debug.stepInto", L.T("command.debug.stepInto", "Debug: Step Into"), "F11", () => _ = _debug?.StepInAsync(),
            when: () => _debug?.State == DebugState.Stopped);
        Command("debug.stepOut", L.T("command.debug.stepOut", "Debug: Step Out"), "Shift+F11", () => _ = _debug?.StepOutAsync(),
            when: () => _debug?.State == DebugState.Stopped);
        Command("debug.pause", L.T("command.debug.pause", "Debug: Pause"), "F6", () => _ = _debug?.PauseAsync(),
            when: () => _debug?.State == DebugState.Running);
        Command("debug.removeAllBreakpoints", L.T("command.debug.removeAllBreakpoints", "Remove All Breakpoints"), null,
            () => _breakpoints.Clear(), when: () => _breakpoints.Files.Count > 0);

        Command("view.debug", L.T("command.view.debug", "Show the Debug Panel"), "Ctrl+Shift+D", () => EnsureDebugPanel()?.Show(),
            when: () => _languages.Debuggers.Count > 0);

        BuildDebugBar();
        EnsureDebugPanel();
    }

    /// <summary>
    /// The Debug panel exists only when an enabled language plugin declares a debugger; it is added the first
    /// time one is there (at start, or when a session starts after a plugin was enabled).
    /// </summary>
    private ISidePanel? EnsureDebugPanel()
    {
        if (_debugSlot is null && _languages.Debuggers.Count > 0)
        {
            _debugSlot = ((IIdeHost)this).AddSidePanel(new SidePanelOptions
            {
                Id = "debug",
                Title = L.T("panels.debug", "Debug"),
                ToolTip = "Ctrl+Shift+D",
                Icon = Icons.Debug,
                CreateContent = () =>
                {
                    _debugPanel = new DebugPanel(_breakpoints, (file, line) => _ = ((IIdeHost)this).OpenFileAtAsync(file, line - 1, 0),
                        _settings.WatchExpressions, () => SettingsStore.Save(_settings))
                    {
                        CodeFont = Editor.FontFamily,
                    };
                    _debugPanel.Show(_debug);
                    return _debugPanel;
                },
            });
        }

        return _debugSlot;
    }

    /// <summary>The file's language has a debugger (from an enabled language plugin).</summary>
    private bool CanDebug(string? path) =>
        path is not null && _languages.DebuggerFor(_languages.LanguageIdFor(path)) is not null;

    // ---------- Breakpoints in the editor ----------

    private void ShowBreakpointsOf(EditorView view, string? path)
    {
        view.BreakpointMargin?.Show(_breakpoints, path, CanDebug(path));
        ShowExecutionLine(view);
    }

    private void RedrawBreakpoints()
    {
        foreach (var group in _groups)
        {
            group.View.BreakpointMargin?.InvalidateVisual();
        }
    }

    private void ToggleBreakpointAtCaret()
    {
        if (_active?.FilePath is not { } path)
        {
            return;
        }

        var line = Editor.TextArea.Caret.Line;
        OnBreakpointClicked(line, _breakpoints.Toggle(path, line));
    }

    private void OnBreakpointClicked(int line, bool added) =>
        StatusText.Text = added
            ? L.T("debug.breakpoint.added", "Breakpoint on line {0} · F5 — debug", line)
            : L.T("debug.breakpoint.removed", "Breakpoint on line {0} removed", line);

    /// <summary>Right click on the breakpoint column: enable, disable or remove; set one when the line has none.</summary>
    private void ShowBreakpointMenu(BreakpointMargin margin, int line, Point point)
    {
        if (_active?.FilePath is not { } path)
        {
            return;
        }

        var menu = new ContextMenu();
        if (_breakpoints.At(path, line) is { } breakpoint)
        {
            var toggle = new MenuItem
            {
                Header = breakpoint.Enabled ? L.T("debug.breakpoint.disable", "Disable Breakpoint") : L.T("debug.breakpoint.enable", "Enable Breakpoint"),
            };
            toggle.Click += (_, _) =>
            {
                var copy = breakpoint.Copy();
                copy.Enabled = !breakpoint.Enabled;
                _breakpoints.Set(path, copy);
            };
            var remove = new MenuItem { Header = L.T("debug.breakpoint.remove", "Remove Breakpoint") };
            remove.Click += (_, _) => _breakpoints.Remove(path, line);
            menu.Items.Add(toggle);
            menu.Items.Add(remove);
        }
        else
        {
            var add = new MenuItem { Header = L.T("debug.breakpoint.add", "Add Breakpoint"), InputGesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.F9) };
            add.Click += (_, _) => OnBreakpointClicked(line, _breakpoints.Toggle(path, line));
            menu.Items.Add(add);
        }

        if (_breakpoints.Files.Count > 0)
        {
            menu.Items.Add(new Separator());
            var all = new MenuItem { Header = L.T("command.debug.removeAllBreakpoints", "Remove All Breakpoints") };
            all.Click += (_, _) => _breakpoints.Clear();
            menu.Items.Add(all);
        }

        menu.PlacementTarget = margin;
        menu.Placement = PlacementMode.Pointer;
        menu.Open(margin);
    }

    /// <summary>
    /// Keeps the breakpoints of a file on their code while it is edited (called before each change).
    /// Cheap for files without breakpoints: nothing is read then.
    /// </summary>
    private void ShiftBreakpoints(string path, TextDocument document, DocumentChangeEventArgs e)
    {
        if (_breakpoints.For(path).Count == 0)
        {
            return;
        }

        static int Breaks(string text) => text.Count(c => c == '\n') + text.Count(c => c == '\r') - CrLfPairs(text);
        static int CrLfPairs(string text)
        {
            var count = 0;
            for (var i = text.IndexOf("\r\n", StringComparison.Ordinal); i >= 0; i = text.IndexOf("\r\n", i + 2, StringComparison.Ordinal))
            {
                count++;
            }

            return count;
        }

        var removed = e.RemovalLength == 0 ? 0 : Breaks(e.RemovedText.Text);
        var added = e.InsertionLength == 0 ? 0 : Breaks(e.InsertedText.Text);
        if (removed == 0 && added == 0)
        {
            return;
        }

        var line = document.GetLineByOffset(e.Offset);
        _breakpoints.ShiftLines(path, line.LineNumber, e.Offset == line.Offset, removed, added);
    }

    // ---------- Starting and stepping ----------

    /// <summary>
    /// F5 / ▶: continues a stopped program; otherwise debugs the current file when its language has a debugger,
    /// and runs it (or the chosen configuration) when not.
    /// </summary>
    private async Task DebugOrContinueAsync()
    {
        if (_debug is { State: DebugState.Stopped } stopped)
        {
            await stopped.ContinueAsync();
            return;
        }

        if (IsDebugging)
        {
            return; // starting or running: F5 again does nothing, as in VS Code
        }

        if (_runTarget is not null || !CanDebug(_active?.FilePath))
        {
            await StartRunAsync();
            return;
        }

        await StartDebuggingAsync(_active!.FilePath!);
    }

    private async Task StartDebuggingAsync(string file)
    {
        // Debugging runs the project's code: only in a trusted folder (S3), as a run does.
        if (TrustTarget() is { } folder && !_settings.IsTrusted(folder))
        {
            StatusText.Text = L.T("debug.restricted", "Debugging is off in restricted mode: trust the folder first");
            await AskTrustAsync();
            if (!_settings.IsTrusted(folder))
            {
                return;
            }
        }

        var debugger = _languages.DebuggerFor(_languages.LanguageIdFor(file))!;
        foreach (var tool in debugger.Tools)
        {
            if (await ((IIdeHost)this).EnsureToolAsync(tool, L.T("debug.toolReason", "Debugging needs {0}", tool)) is null)
            {
                StatusText.Text = L.T("debug.notStarted.tool", "Debugging not started: “{0}” is not installed", tool);
                return;
            }
        }

        await SaveAllAsync(); // the program runs what is on screen

        DebugSession? session = null;
        try
        {
            var context = new RunContext(file, _tree.RootPath);
            var configuration = DebugLaunch.Expand(debugger.FileConfiguration() ?? new JsonObject { ["request"] = "launch", ["program"] = "${file}" }, context);
            var request = DebugLaunch.RequestOf(configuration);
            var command = DebugLaunch.AdapterCommand(debugger, id => ((IIdeHost)this).FindTool(id));

            // The adapter runs in the IDE's folder, never the project's (S9: a program named without a path
            // must not be picked up from the project).
            var connection = DapConnection.Start(command.Program, command.Arguments, AppContext.BaseDirectory, command.Environment);
            var client = new DapClient(connection) { RunInTerminal = RunInDebugTerminalAsync };
            session = new DebugSession(client, _breakpoints, Path.GetFileName(file));
            session.Changed += () => Dispatcher.UIThread.Post(() => OnDebugChanged(session));
            session.Output += e => Dispatcher.UIThread.Post(() => OnDebugOutput(e));
            session.Problem += text => Dispatcher.UIThread.Post(() => StatusText.Text = text);
            _debug = session;
            EnsureDebugPanel()?.Show();
            _debugPanel?.Show(session);
            UpdateRunButton();
            StatusText.Text = L.T("debug.starting", "Debugging: starting {0} ({1})…", session.Name, debugger.DisplayName);
            await session.StartAsync(debugger.Type, request, configuration, TimeSpan.FromSeconds(Math.Max(5, debugger.StartTimeout)));
        }
        catch (Exception ex) when (ex is DapException or RunException or System.ComponentModel.Win32Exception or IOException or TimeoutException)
        {
            var detail = session?.Client.Connection.StderrTail is { Length: > 0 } stderr ? " — " + stderr.Split('\n').Last(l => l.Trim().Length > 0).Trim() : "";
            StatusText.Text = L.T("debug.notStarted", "Debugging not started: {0}", ex.Message) + detail;
            if (session is not null)
            {
                await session.DisposeAsync();
            }

            if (ReferenceEquals(_debug, session))
            {
                _debug = null;
            }

            UpdateRunButton();
        }
    }

    /// <summary>
    /// The debugger asks to start the program in a terminal (so it can read the keyboard): a tab "🐞 name",
    /// which stays after the program ends, with how it ended.
    /// </summary>
    private Task<DapRunInTerminalResult> RunInDebugTerminalAsync(DapRunInTerminalArguments arguments)
    {
        var done = new TaskCompletionSource<DapRunInTerminalResult>();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (_debugTerminal is { } previous)
                {
                    CloseTerminal(previous);
                }

                var title = DebugTitlePrefix + (_debug?.Name ?? arguments.Title ?? "");
                var profile = new ShellProfile(DebugProfileId, title, arguments.Args[0], arguments.Args.Skip(1).ToList(), ShellKind.Cmd);
                var terminal = new TerminalSession(profile, title);
                terminal.Exited += OnTerminalExited;
                OpenTerminalPanel();
                TerminalHost.Children.Add(terminal.View);
                _terminals.Add(terminal);
                ApplyTerminalTheme(terminal);
                ActivateTerminal(terminal);
                _debugTerminal = terminal;

                var environment = arguments.Env?.Where(e => e.Value is not null).ToDictionary(e => e.Key, e => e.Value!);
                var folder = Directory.Exists(arguments.Cwd) ? arguments.Cwd : _tree.RootPath ?? AppContext.BaseDirectory;
                await terminal.StartAsync(folder, environment);
                done.TrySetResult(new DapRunInTerminalResult(null));
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        });
        return done.Task;
    }

    private void OnDebugExited(TerminalSession session, int exitCode)
    {
        session.WriteNotice(exitCode == TerminalSession.StoppedExitCode
            ? L.T("debug.terminal.stopped", "Stopped")
            : L.T("debug.terminal.exited", "Finished with code {0}", exitCode));
        session.Title = (exitCode == 0 ? "✓ " : "■ ") + session.Profile.Name[DebugTitlePrefix.Length..];
    }

    private void StopRunOrDebug()
    {
        if (IsDebugging)
        {
            _ = _debug!.StopAsync();
        }
        else
        {
            StopRun();
        }
    }

    /// <summary>
    /// Text from the debugger, and the program's output when it does not run in a terminal: into the panel's
    /// console. An "important" message also goes to the status bar.
    /// </summary>
    private void OnDebugOutput(DapOutputEvent e)
    {
        if (e.Category is "telemetry" || e.Output.Length == 0)
        {
            return;
        }

        _debugPanel?.AppendOutput(e.Output, e.Category);
        if (e.Category is "important")
        {
            StatusText.Text = e.Output.Trim();
        }
    }

    private void OnDebugChanged(DebugSession session)
    {
        if (!ReferenceEquals(session, _debug))
        {
            return;
        }

        switch (session.State)
        {
            case DebugState.Running:
                StatusText.Text = L.T("debug.running", "Debugging {0} · F6 — pause, Shift+F5 — stop", session.Name);
                break;
            case DebugState.Stopped when session.CurrentFrame is { } frame:
                ShowStop(session, frame);
                break;
            case DebugState.Ended:
                StatusText.Text = session.ExitCode is { } code
                    ? L.T("debug.ended.code", "Debugging ended · exit code {0}", code)
                    : L.T("debug.ended", "Debugging ended");
                _debug = null;
                _ = session.DisposeAsync();
                break;
        }

        UpdateRunButton();
        _debugPanel?.Show(_debug);
        foreach (var group in _groups)
        {
            ShowExecutionLine(group.View);
        }
    }

    /// <summary>The program stopped: open the frame's file at its line, say why, bring the window up.</summary>
    private void ShowStop(DebugSession session, DapStackFrame frame)
    {
        var why = session.StopEvent?.Reason switch
        {
            "breakpoint" => L.T("debug.stopped.breakpoint", "Paused on a breakpoint"),
            "step" => L.T("debug.stopped.step", "Paused after a step"),
            "exception" => L.T("debug.stopped.exception", "Paused on an exception"),
            "pause" => L.T("debug.stopped.pause", "Paused"),
            "entry" => L.T("debug.stopped.entry", "Paused at the start"),
            _ => L.T("debug.stopped", "Paused"),
        };
        var where = frame.Source?.Path is { } path ? $"{Path.GetFileName(path)}:{frame.Line}" : frame.Name;
        var details = session.StopEvent?.Text ?? session.StopEvent?.Description;
        StatusText.Text = L.T("debug.stopped.status", "{0} · {1}", why, where)
                          + (details is { Length: > 0 } && session.StopEvent?.Reason == "exception" ? " · " + details : "")
                          + L.T("debug.stopped.keys", " · F5 — continue, F10 — step over, F11 — into");

        if (frame.Source?.Path is { } file && File.Exists(file))
        {
            var line = Math.Max(0, frame.Line - 1);
            var column = Math.Max(0, frame.Column - 1);
            _ = NavigateToAsync(new SourceLocation(file, line, column, line, column));
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    /// <summary>The arrow and the band on the line the program stopped on, in the editor showing its file.</summary>
    private void ShowExecutionLine(EditorView view)
    {
        var frame = _debug is { State: DebugState.Stopped } session ? session.CurrentFrame : null;
        var path = view.Tab?.FilePath ?? (ReferenceEquals(view, _view) ? _active?.FilePath : null);
        int? line = frame?.Source?.Path is { } framePath && path is not null && string.Equals(Path.GetFullPath(framePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
            ? frame.Line
            : null;
        if (view.BreakpointMargin is { } margin)
        {
            margin.ExecutionLine = line;
        }

        if (view.ExecutionLine is { } band && band.Line != line)
        {
            band.Line = line;
            band.IsTopFrame = frame is not null && _debug!.Frames.FirstOrDefault(f => f.Source?.Path is { Length: > 0 }) == frame;
            view.Editor.TextArea.TextView.Redraw();
        }
    }

    // ---------- The stepping buttons in place of ▶ ----------

    private void BuildDebugBar()
    {
        Button Make(string icon, string name, string tip, Action click)
        {
            var button = new Button { Content = IconView.Create(icon, 17) };
            button.Classes.Add("topIcon");
            Avalonia.Automation.AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) => click();
            return button;
        }

        _continueButton = Make(Icons.Continue, L.T("debug.continue", "Continue"), L.T("debug.continue.tip", "Continue (F5)"), OnContinueOrPauseClick);
        _debugBar = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 2, IsVisible = false, Margin = new Thickness(0, 0, 6, 0) };
        _debugBar.Children.Add(_continueButton);
        _debugBar.Children.Add(Make(Icons.StepOver, L.T("debug.stepOver", "Step Over"), L.T("debug.stepOver.tip", "Step Over (F10)"), () => _ = _debug?.StepOverAsync()));
        _debugBar.Children.Add(Make(Icons.StepInto, L.T("debug.stepInto", "Step Into"), L.T("debug.stepInto.tip", "Step Into (F11)"), () => _ = _debug?.StepInAsync()));
        _debugBar.Children.Add(Make(Icons.StepOut, L.T("debug.stepOut", "Step Out"), L.T("debug.stepOut.tip", "Step Out (Shift+F11)"), () => _ = _debug?.StepOutAsync()));
        _debugBar.Children.Add(Make(Icons.Stop, L.T("debug.stop", "Stop"), L.T("debug.stop.tip", "Stop Debugging (Shift+F5)"), StopRunOrDebug));

        var parent = (Panel)RunButton.Parent!;
        parent.Children.Insert(parent.Children.IndexOf(RunButton), _debugBar);
    }

    /// <summary>While a session lasts the stepping buttons replace ▶ and its list; the first one continues or pauses.</summary>
    private void UpdateDebugBar()
    {
        if (_debugBar is null || _continueButton is null)
        {
            return;
        }

        var debugging = IsDebugging;
        _debugBar.IsVisible = debugging;
        RunButton.IsVisible = !debugging;
        RunTargetButton.IsVisible = !debugging;
        if (!debugging)
        {
            return;
        }

        var stopped = _debug!.State == DebugState.Stopped;
        _continueButton.Content = IconView.Create(stopped ? Icons.Continue : Icons.Pause, 17);
        ToolTip.SetTip(_continueButton, stopped ? L.T("debug.continue.tip", "Continue (F5)") : L.T("debug.pause.tip", "Pause (F6)"));
        Avalonia.Automation.AutomationProperties.SetName(_continueButton, stopped ? L.T("debug.continue", "Continue") : L.T("debug.pause", "Pause"));
        foreach (var step in _debugBar.Children.Skip(1).Take(3))
        {
            step.IsEnabled = stopped;
        }
    }

    private void OnContinueOrPauseClick()
    {
        if (_debug?.State == DebugState.Running)
        {
            _ = _debug.PauseAsync();
        }
        else
        {
            _ = DebugOrContinueAsync();
        }
    }
}
