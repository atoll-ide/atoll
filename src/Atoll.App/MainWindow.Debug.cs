using Avalonia.Media;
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

    /// <summary>The debug tab runs the adapter itself (<see cref="DebuggerContribution.Console"/>): stopped when the session ends.</summary>
    private bool _debugTerminalIsAdapter;
    private Border? _debugBar;
    private StackPanel? _debugSteps;

    /// <summary>Continue (green, the main action) and Stop (red) on the debug bar; the same in every theme, like the breakpoint dot.</summary>
    private static readonly IBrush ContinueBrush = new SolidColorBrush(Color.Parse("#4CC38A"));
    private static readonly IBrush StopBrush = new SolidColorBrush(Color.Parse("#F0605D"));
    private DebugPanel? _debugPanel;
    private string? _debugType;

    /// <summary>What the session debugs, to start it again (Ctrl+Shift+F5): a file, or a configuration of .ide/launch.json.</summary>
    private (string? File, string? Configuration, bool NoDebug, PackageScript? Script) _debugStart;

    /// <summary>A debugger's preparation (a build) is running: F5 waits for it.</summary>
    private bool _debugPreparing;

    /// <summary>A session is being set up (trust, tools, checks, the adapter starting): F5 again does not start a second one.</summary>
    private bool _debugStarting;

    /// <summary>The configuration of .ide/launch.json chosen in the ▶ list (then F5 debugs it), or null.</summary>
    private string? _debugTarget;
    private ISidePanel? _debugSlot;
    private Button? _continueButton;

    private bool IsDebugging => _debug is { State: not DebugState.Ended };

    private void InitDebug()
    {
        _breakpoints.Load(_settings.Breakpoints);
        void OnChanged()
        {
            _settings.Breakpoints = _breakpoints.Snapshot();
            SettingsStore.Save(_settings);
            RedrawBreakpoints();
        }

        _breakpoints.Changed += _ =>
        {
            // At once when possible: another window's breakpoints may come in between and must not be lost.
            if (Dispatcher.UIThread.CheckAccess())
            {
                OnChanged();
            }
            else
            {
                Dispatcher.UIThread.Post(OnChanged);
            }
        };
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

        Command("debug.configure", L.T("command.debug.configure", "Edit Debug Configurations (.ide/launch.json)"), null,
            () => _ = EditDebugConfigurationsAsync(), when: () => _languages.Debuggers.Count > 0);
        Command("debug.restart", L.T("command.debug.restart", "Restart Debugging"), "Ctrl+Shift+F5", () => _ = RestartDebuggingAsync(),
            when: () => IsDebugging);
        Command("view.debug", L.T("command.view.debug", "Show the Debug Panel"), "Ctrl+Shift+D", () => EnsureDebugPanel()?.Show(),
            when: () => _languages.Debuggers.Count > 0);

        BuildDebugBar(); // the panel comes with the plugins: RebuildLanguages
        _editorService.AddFirstHoverProvider(new DebugHoverProvider(this));
    }

    /// <summary>
    /// During a pause the mouse on a name shows its value in the current frame (evaluated in the "hover"
    /// context, only names and member chains: <see cref="DebugHover"/>); otherwise it says nothing and the
    /// language server's hover shows.
    /// </summary>
    private sealed class DebugHoverProvider(MainWindow owner) : IHoverProvider
    {
        public async Task<EditorHover?> GetHoverAsync(IEditorDocument document, int offset, System.Threading.CancellationToken cancellationToken)
        {
            if (owner._debug is not { State: DebugState.Stopped } session || owner._active?.Document is not { } text
                || !string.Equals(owner._active.FilePath, document.FilePath, StringComparison.OrdinalIgnoreCase)
                || offset < 0 || offset >= text.TextLength)
            {
                return null;
            }

            var line = text.GetLineByOffset(offset);
            if (DebugHover.ExpressionAt(text.GetText(line), offset - line.Offset) is not { } target)
            {
                return null;
            }

            try
            {
                var result = await session.Client.EvaluateAsync(target.Expression, session.CurrentFrame?.Id, "hover", cancellationToken);
                if (cancellationToken.IsCancellationRequested || result.Result.Length == 0)
                {
                    return null;
                }

                var type = result.Type is { Length: > 0 } t ? $"*{t}*\n\n" : "";
                var value = result.Result.Length > 2000 ? result.Result[..2000] + "…" : result.Result;
                return new EditorHover($"{type}```\n{target.Expression} = {value}\n```", line.Offset + target.Start, line.Offset + target.End);
            }
            catch (DapException)
            {
                return null; // not a value here (a keyword the list misses, a name out of scope): the usual hover
            }
        }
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
                        _settings.WatchExpressions, () => SettingsStore.Save(_settings), SetExceptionFilters)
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

    /// <summary>
    /// F5 on a file nothing enabled can debug or run: offers the plugin that debugs it (a page: the JavaScript plugin),
    /// or explains that the file is part of a page and needs a configuration (.tsx). False: neither, run as usual.
    /// </summary>
    private bool ExplainNoDebugger(string path)
    {
        var language = _languages.LanguageIdFor(path);
        if (Atoll.Core.Running.RunPlanner.RunnerFor(language, _languages.Runners) is not null)
        {
            return false;
        }

        if (_languages.TakesBreakpoints(language))
        {
            StatusText.Text = L.T("debug.notStarted.check", "Debugging not started — the reason is above the editor");
            _ = ShowDebugCheckAsync(L.T("debug.partOfProgram", "“{0}” does not start by itself: choose a configuration that starts the program or opens its page in the list next to ▶", Path.GetFileName(path)));
            return true;
        }

        return OfferDebuggerFor(path, language);
    }

    // ---------- Breakpoints in the editor ----------

    private void ShowBreakpointsOf(EditorView view, string? path)
    {
        view.BreakpointMargin?.Show(_breakpoints, path, path is not null && _languages.TakesBreakpoints(_languages.LanguageIdFor(path)));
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
            menu.Items.Add(new Separator());
            menu.Items.Add(BreakpointTextItem(path, line, breakpoint, log: false));
            menu.Items.Add(BreakpointTextItem(path, line, breakpoint, log: true));
        }
        else
        {
            var add = new MenuItem { Header = L.T("debug.breakpoint.add", "Add Breakpoint"), InputGesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.F9) };
            add.Click += (_, _) => OnBreakpointClicked(line, _breakpoints.Toggle(path, line));
            menu.Items.Add(add);
            menu.Items.Add(BreakpointTextItem(path, line, null, log: false));
            menu.Items.Add(BreakpointTextItem(path, line, null, log: true));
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
    /// "Condition…" (stop only when an expression is true) or "Log Message…" (print instead of stopping, {expr}
    /// in braces is evaluated): asks for the text; an empty one removes it, and with nothing left of a breakpoint
    /// set this way the plain breakpoint stays.
    /// </summary>
    private MenuItem BreakpointTextItem(string path, int line, Breakpoint? breakpoint, bool log)
    {
        var header = (log, breakpoint is null) switch
        {
            (false, true) => L.T("debug.breakpoint.addConditional", "Add Conditional Breakpoint…"),
            (false, false) => L.T("debug.breakpoint.editCondition", "Edit Condition…"),
            (true, true) => L.T("debug.breakpoint.addLogpoint", "Add Logpoint…"),
            (true, false) => L.T("debug.breakpoint.editLogMessage", "Edit Log Message…"),
        };
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) =>
        {
            var current = log ? breakpoint?.LogMessage : breakpoint?.Condition;
            var text = await new InputDialog(
                log ? L.T("debug.logpoint.title", "Logpoint") : L.T("debug.condition.title", "Breakpoint Condition"),
                log ? L.T("debug.logpoint.prompt", "Message to print on line {0} instead of stopping; expressions in braces are evaluated, e.g. x = {{x}}:", line)
                    : L.T("debug.condition.prompt", "Stop on line {0} only when this expression is true:", line),
                current ?? "") { AllowEmpty = true }.ShowDialog<string?>(this);
            if (text is null)
            {
                return; // cancelled
            }

            var updated = breakpoint?.Copy() ?? new Breakpoint { Line = line };
            if (log)
            {
                updated.LogMessage = text.Trim().Length > 0 ? text.Trim() : null;
            }
            else
            {
                updated.Condition = text.Trim().Length > 0 ? text.Trim() : null;
            }

            _breakpoints.Set(path, updated);
            if (_debug?.Client.Capabilities is { } capabilities && ((log && !capabilities.SupportsLogPoints) || (!log && !capabilities.SupportsConditionalBreakpoints)))
            {
                StatusText.Text = L.T("debug.breakpoint.unsupported", "This debugger does not support it: the breakpoint stops every time");
            }
        };
        return item;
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
        if (removed > 0 && added > 0)
        {
            // Lines replaced by lines (a reload from disk, Replace All): match them, or every breakpoint of the block
            // would end on its first line.
            var last = document.GetLineByOffset(e.Offset + e.RemovalLength);
            var end = e.Offset + e.RemovalLength;
            var oldBlock = document.GetText(line.Offset, last.EndOffset - line.Offset);
            var newBlock = document.GetText(line.Offset, e.Offset - line.Offset) + e.InsertedText.Text + document.GetText(end, last.EndOffset - end);
            _breakpoints.ReplaceLines(path, line.LineNumber, SplitLines(oldBlock), SplitLines(newBlock));
            return;
        }

        _breakpoints.ShiftLines(path, line.LineNumber, e.Offset == line.Offset, removed, added);
    }

    private static string[] SplitLines(string text) => text.Split(["\r\n", "\r", "\n"], StringSplitOptions.None);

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

        if (IsDebugging || _debugPreparing || _debugStarting)
        {
            return; // building, starting or running: F5 again does nothing, as in VS Code
        }

        if (_debugTarget is { } configuration)
        {
            await StartDebuggingAsync(null, configuration, noDebug: false);
            return;
        }

        if (await FindRunScriptAsync() is { } script && CanDebugScript(script))
        {
            // Asked before the start is under way: a strip left open must not keep F5 from anything else.
            if (await TrustToRunAsync() && await PrepareScriptAsync(script) && !IsDebugging && !_debugStarting)
            {
                if (IsRunning && string.Equals(_runSession!.Profile.Name, "▶ " + _runTarget, StringComparison.Ordinal))
                {
                    CloseTerminal(_runSession); // the same script: two servers would fight for the port
                }

                await StartDebuggingAsync(null, null, noDebug: false, script);
            }

            return;
        }

        if (_runTarget is not null || !CanDebug(_active?.FilePath))
        {
            if (_runTarget is null && _active?.FilePath is { } path && ExplainNoDebugger(path))
            {
                return;
            }

            await StartRunAsync();
            return;
        }

        await StartDebuggingAsync(_active!.FilePath!);
    }

    private Task StartDebuggingAsync(string file) => StartDebuggingAsync(file, null, noDebug: false);

    /// <summary>
    /// Starts a session for <paramref name="file"/> (its language's debugger, the debugger's first "launch"
    /// configuration) or for the configuration of .ide/launch.json named <paramref name="launchName"/> (read anew,
    /// so edits count). <paramref name="noDebug"/>: Ctrl+F5 on a configuration — the debugger runs the program
    /// without stopping anywhere.
    /// </summary>
    private async Task StartDebuggingAsync(string? file, string? launchName, bool noDebug, PackageScript? script = null)
    {
        if (_debugStarting)
        {
            return; // one is being set up already: two would start the program twice and leave an adapter behind
        }

        _debugStarting = true;
        try
        {
            await StartDebuggingCoreAsync(file, launchName, noDebug, script);
        }
        finally
        {
            _debugStarting = false;
        }
    }

    private async Task StartDebuggingCoreAsync(string? file, string? launchName, bool noDebug, PackageScript? script)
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

        DebuggerContribution debugger;
        JsonObject configuration;
        string name;
        if (launchName is not null)
        {
            LaunchConfiguration? launch;
            try
            {
                launch = _tree.RootPath is { } root
                    ? LaunchFile.Load(root).FirstOrDefault(c => string.Equals(c.Name, launchName, StringComparison.OrdinalIgnoreCase))
                    : null;
            }
            catch (RunException ex)
            {
                StatusText.Text = L.T("debug.notStarted", "Debugging not started: {0}", ex.Message);
                return;
            }

            if (launch is null)
            {
                StatusText.Text = L.T("debug.notStarted.noConfiguration", "Debugging not started: .ide/launch.json has no configuration “{0}”", launchName);
                return;
            }

            if (_languages.DebuggerOfType(launch.Type) is not { } found)
            {
                StatusText.Text = L.T("debug.notStarted.noDebugger", "Debugging not started: no enabled plugin debugs “{0}” — the type of “{1}”", launch.Type, launch.Name);
                return;
            }

            debugger = found;
            configuration = (JsonObject)launch.Body.DeepClone();
            name = launch.Name;
        }
        else if (script is not null)
        {
            if (_languages.DebuggerOfType("node") is not { } node || FindPackageManager(script) is not { } manager)
            {
                StatusText.Text = L.T("debug.notStarted.script", "Debugging not started: the Node.js debugger or {0} is not there any more", script.Manager);
                return;
            }

            debugger = node;
            configuration = DebugLaunch.ScriptConfiguration(node, script, manager);
            name = $"{script.Manager}: {script.Name}";
        }
        else
        {
            debugger = _languages.DebuggerFor(_languages.LanguageIdFor(file!))!;
            configuration = debugger.FileConfiguration() ?? new JsonObject { ["request"] = "launch", ["program"] = "${file}" };
            name = Path.GetFileName(file!);
        }

        if (noDebug)
        {
            configuration["noDebug"] = true;
        }

        // Attaching to a program that carries its adapter (debugpy "--listen"): connect to it, nothing to install or start.
        var address = debugger.ConnectOnAttach ? DebugLaunch.AttachAddress(configuration) : null;
        if (address is null && DebugLaunch.RunsOnNode(debugger) && !await EnsureDebugNodeAsync())
        {
            return;
        }

        Dictionary<string, string>? serverVariables = null;
        if (address is null && debugger.LanguageServer.Length > 0)
        {
            serverVariables = await DebugServerVariablesAsync(debugger);
            if (serverVariables is null)
            {
                return;
            }
        }

        foreach (var tool in address is null ? debugger.Tools : [])
        {
            if (!DebugLaunch.NeedsToolFolder(debugger, tool) && await MachineHasToolAsync(tool))
            {
                continue; // run by name: the machine's copy (an installed .NET SDK) is as good
            }

            if (await ((IIdeHost)this).EnsureToolAsync(tool, L.T("debug.toolReason", "Debugging needs {0}", tool)) is null)
            {
                StatusText.Text = L.T("debug.notStarted.tool", "Debugging not started: “{0}” is not installed", tool);
                return;
            }
        }

        CloseBanner("debug.check", -1); // the advice of an earlier attempt
        await SaveAllAsync(); // the program runs what is on screen

        DebugSession? session = null;
        try
        {
            var context = new RunContext(file ?? _active?.FilePath, _tree.RootPath);
            if (address is null && debugger.Prepare.Count > 0 && DebugPrepare.IsNeeded(configuration))
            {
                // Build first (C#: the project, then the path of the program it made); the output goes to the panel's console.
                _debugPreparing = true;
                UpdateRunButton();
                EnsureDebugPanel()?.Show();
                _debugPanel?.AppendOutput(L.T("debug.preparing.console", "Preparing {0}…", name) + "\n", "console");
                StatusText.Text = L.T("debug.preparing", "Debugging: building {0}…", name);
                try
                {
                    var languageId = context.File is { } source ? _languages.LanguageIdFor(source) : null;
                    var prepared = await DebugPrepare.RunAsync(debugger, languageId, context, _tree.RootPath ?? AppContext.BaseDirectory,
                        line => Dispatcher.UIThread.Post(() => _debugPanel?.AppendOutput(line + "\n", "stdout")));
                    context = context with { Prepared = prepared };
                }
                finally
                {
                    _debugPreparing = false;
                    UpdateRunButton();
                }
            }

            if (address is null)
            {
                var data = DebugLaunch.NeedsDataFolder(debugger, configuration)
                    ? await DebugLaunch.FreeDataFolderAsync(Path.Combine(SettingsStore.Folder, "debug", debugger.Type))
                    : null;
                DebugLaunch.ApplyDefaults(debugger, configuration, _tree.RootPath, data);
            }

            configuration = DebugLaunch.Expand(configuration, context);
            var request = DebugLaunch.RequestOf(configuration);
            // Ctrl+F5 ("noDebug") only runs the program: what debugging needs (Xdebug) does not matter then.
            if (address is null && !noDebug && debugger.Checks.Count > 0
                && await DebugCheck.FirstFailureAsync(debugger.Checks, configuration, AppContext.BaseDirectory) is { } missing)
            {
                // E.g. a PHP without Xdebug: nothing would ever stop. The advice is long for the status bar: a strip.
                StatusText.Text = L.T("debug.notStarted.check", "Debugging not started — the reason is above the editor");
                _ = ShowDebugCheckAsync(missing);
                return;
            }

            DapConnection connection;
            int? serverPort = null;
            if (address is { } target)
            {
                StatusText.Text = L.T("debug.connecting", "Debugging: connecting to {0}:{1}…", target.Host, target.Port);
                connection = await DapConnection.ConnectAsync(target.Host, target.Port, TimeSpan.FromSeconds(10));
            }
            else
            {
                // ${node}: the IDE's own Node.js (installed with the TypeScript server), else the one on PATH.
                var variables = new Dictionary<string, string>
                {
                    ["node"] = new Atoll.Languages.Lsp.NodeRuntime(Path.Combine(Atoll.Core.Settings.SettingsStore.Folder, "runtime", "node")).NodePath ?? "node",
                };
                foreach (var (key, value) in serverVariables ?? [])
                {
                    variables[key] = value;
                }

                if (debugger.Server)
                {
                    serverPort = DapConnection.FreePort();
                    variables["port"] = serverPort.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                var pipe = debugger.Console ? DapConnection.FreePipeName() : null;
                if (pipe is not null)
                {
                    variables["pipe"] = pipe;
                }

                var command = DebugLaunch.AdapterCommand(debugger, id => ((IIdeHost)this).FindTool(id), variables);

                // The adapter runs in the IDE's folder, never the project's (S9: a program named without a path
                // must not be picked up from the project).
                if (pipe is not null)
                {
                    var terminal = await OpenDebugTerminalAsync(name, command.Program, command.Arguments, AppContext.BaseDirectory, command.Environment);
                    _debugTerminalIsAdapter = true;
                    try
                    {
                        connection = await DapConnection.ConnectPipeAsync(pipe, TimeSpan.FromSeconds(Math.Max(5, debugger.StartTimeout)),
                            () => !_terminals.Contains(terminal) || terminal.HasExited);
                        if (debugger.ConsoleKeyEvent.Length > 0)
                        {
                            connection.EventReceived += (name, _) =>
                            {
                                if (name == debugger.ConsoleKeyEvent)
                                {
                                    // VS Code's PowerShell extension sends "p" too: the adapter throws it away.
                                    Dispatcher.UIThread.Post(() => terminal.SendText("p"));
                                }
                            };
                        }
                    }
                    catch
                    {
                        terminal.Stop(); // what it printed stays in the tab: the reason
                        throw;
                    }
                }
                else
                {
                    connection = serverPort is { } port
                        ? await DapConnection.StartServerAsync(command.Program, command.Arguments, AppContext.BaseDirectory, command.Environment,
                            port, TimeSpan.FromSeconds(Math.Max(5, debugger.StartTimeout)))
                        : DapConnection.Start(command.Program, command.Arguments, AppContext.BaseDirectory, command.Environment);
                }
            }

            var client = new DapClient(connection) { RunInTerminal = RunInDebugTerminalAsync };
            session = new DebugSession(client, _breakpoints, name, serverPort is { } childPort
                ? token => DapConnection.ConnectAsync("127.0.0.1", childPort, TimeSpan.FromSeconds(10), token)
                : null) { HiddenExceptionFilters = debugger.HiddenExceptionFilters, ExceptionFilterLabels = debugger.ExceptionFilterLabels };
            session.Changed += () => Dispatcher.UIThread.Post(() => OnDebugChanged(session));
            session.Output += e => Dispatcher.UIThread.Post(() => OnDebugOutput(e));
            session.Problem += text => Dispatcher.UIThread.Post(() => StatusText.Text = text);
            _debug = session;
            EnsureDebugPanel()?.Show();
            _debugPanel?.Show(session);
            UpdateRunButton();
            StatusText.Text = L.T("debug.starting", "Debugging: starting {0} ({1})…", session.Name, debugger.DisplayName);
            _debugStart = (file, launchName, noDebug, script);
            _debugType = debugger.Type;
            await session.StartAsync(debugger.Type, request, configuration, TimeSpan.FromSeconds(Math.Max(5, debugger.StartTimeout)),
                _settings.ExceptionFilters.TryGetValue(debugger.Type, out var filters) ? filters : null);
            _debugPanel?.Show(session); // the exception filters are known now
        }
        catch (Exception ex) when (ex is DapException or RunException or System.ComponentModel.Win32Exception or IOException or TimeoutException)
        {
            var detail = session?.RootClient.Connection.StderrTail is { Length: > 0 } stderr ? " — " + stderr.Split('\n').Last(l => l.Trim().Length > 0).Trim() : "";
            // An adapter may answer with a whole stack trace: its first line here, all of it in the panel's console.
            var lines = ex.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length > 1)
            {
                _debugPanel?.AppendOutput(ex.Message.TrimEnd() + "\n", "stderr");
                detail = "";
            }

            StatusText.Text = L.T("debug.notStarted", "Debugging not started: {0}", lines.FirstOrDefault() ?? ex.Message) + detail;
            if (session is not null)
            {
                await session.DisposeAsync();
            }

            if (ReferenceEquals(_debug, session))
            {
                _debug = null;
            }

            StopAdapterTerminal();
            UpdateRunButton();
            _debugPanel?.Show(_debug); // not "Starting…" any more
        }
    }

    /// <summary>The session ended: let the adapter go, then the console it ran in (its output stays in the tab).</summary>
    private async Task EndDebugSessionAsync(DebugSession session)
    {
        await session.DisposeAsync();
        if (_debug is null)
        {
            StopAdapterTerminal();
        }
    }

    private void StopAdapterTerminal()
    {
        if (_debugTerminalIsAdapter && _debugTerminal is { HasExited: false } terminal)
        {
            terminal.Stop();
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
                var environment = arguments.Env?.Where(e => e.Value is not null).ToDictionary(e => e.Key, e => e.Value!);
                var folder = Directory.Exists(arguments.Cwd) ? arguments.Cwd : _tree.RootPath ?? AppContext.BaseDirectory;
                await OpenDebugTerminalAsync(_debug?.Name ?? arguments.Title ?? "", arguments.Args[0], arguments.Args.Skip(1).ToList(), folder, environment);
                _debugTerminalIsAdapter = false;
                done.TrySetResult(new DapRunInTerminalResult(null));
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        });
        return done.Task;
    }

    /// <summary>The tab "🐞 name" running a program (the debugged one, or an adapter that is its console); replaces the last one.</summary>
    private async Task<TerminalSession> OpenDebugTerminalAsync(string name, string program, IReadOnlyList<string> arguments, string folder,
        IReadOnlyDictionary<string, string>? environment)
    {
        if (_debugTerminal is { } previous)
        {
            CloseTerminal(previous);
        }

        var title = DebugTitlePrefix + name;
        var profile = new ShellProfile(DebugProfileId, title, program, arguments.ToList(), ShellKind.Cmd);
        var terminal = new TerminalSession(profile, title);
        terminal.Exited += OnTerminalExited;
        OpenTerminalPanel();
        TerminalHost.Children.Add(terminal.View);
        AttachSpeech(terminal);
        _terminals.Add(terminal);
        ApplyTerminalTheme(terminal);
        ActivateTerminal(terminal);
        _debugTerminal = terminal;
        await terminal.StartAsync(folder, environment);
        return terminal;
    }

    private void OnDebugExited(TerminalSession session, int exitCode)
    {
        if (ReferenceEquals(session, _debugTerminal) && _debugTerminalIsAdapter && _debug is null)
        {
            // The adapter that was the console, let go with its session: the program's end is in the session.
            session.WriteNotice(L.T("debug.ended", "Debugging ended"));
            session.Title = "✓ " + session.Profile.Name[DebugTitlePrefix.Length..];
            return;
        }

        session.WriteNotice(exitCode == TerminalSession.StoppedExitCode
            ? L.T("debug.terminal.stopped", "Stopped")
            : L.T("debug.terminal.exited", "Finished with code {0}", exitCode));
        session.Title = (exitCode == 0 ? "✓ " : "■ ") + session.Profile.Name[DebugTitlePrefix.Length..];
    }

    /// <summary>The panel's exception switches: remembered for this debugger, applied to the running session.</summary>
    private void SetExceptionFilters(IReadOnlyList<string> filters)
    {
        if (_debugType is { } type)
        {
            _settings.ExceptionFilters[type] = filters.ToList();
            SettingsStore.Save(_settings);
        }

        _ = _debug?.SetExceptionFiltersAsync(filters);
    }

    /// <summary>Ctrl+Shift+F5: the session ends and the same file is debugged again.</summary>
    private async Task RestartDebuggingAsync()
    {
        if (_debug is not { } session)
        {
            return;
        }

        var (file, launchName, noDebug, script) = _debugStart;

        await session.DisposeAsync(); // stops it and lets the adapter go
        if (_debugTerminal is { } terminal)
        {
            CloseTerminal(terminal);
            _debugTerminal = null;
        }

        await StartDebuggingAsync(file, launchName, noDebug, script);
    }

    /// <summary>
    /// For a debugger that runs from a language server's files: the server installed (offered with the strip when
    /// missing) and its placeholders, or null — then the status bar says why.
    /// </summary>
    private async Task<Dictionary<string, string>?> DebugServerVariablesAsync(DebuggerContribution debugger)
    {
        var definition = _languages.Servers.FirstOrDefault(s => s.PluginId == debugger.PluginId
                                                              && string.Equals(s.Id, debugger.LanguageServer, StringComparison.OrdinalIgnoreCase));
        if (definition is null || _languageHost is null)
        {
            StatusText.Text = L.T("debug.notStarted.tool", "Debugging not started: “{0}” is not installed", debugger.LanguageServer);
            return null;
        }

        if (!_languageHost.IsInstalled(definition))
        {
            await _languageHost.OfferInstallAsync(definition);
            if (!_languageHost.IsInstalled(definition))
            {
                StatusText.Text = L.T("debug.notStarted.tool", "Debugging not started: “{0}” is not installed", definition.Name);
                return null;
            }
        }

        var (files, data) = _languageHost.FoldersOf(definition);
        Directory.CreateDirectory(data);
        var host = definition.Archive?.Host is { Count: > 0 } hosts ? Atoll.Languages.Lsp.ServerInstaller.FindHost(hosts) : null;
        return new Dictionary<string, string>
        {
            ["serverDir"] = files,
            ["serverData"] = data,
            ["serverHost"] = host ?? "",
        };
    }

    /// <summary>Whether the IDE's copy or a good enough copy on the machine is there.</summary>
    private async Task<bool> MachineHasToolAsync(string toolId)
    {
        if (_languages.Tools.FirstOrDefault(t => string.Equals(t.Id, toolId, StringComparison.OrdinalIgnoreCase)) is not { } definition)
        {
            return false;
        }

        var lookup = Atoll.Core.Toolchain.ToolResolver.SystemLookup();
        var status = await Task.Run(() => Atoll.Core.Toolchain.ToolResolver.ResolveAsync(definition, _toolStore, lookup));
        return status.IsUsable;
    }

    /// <summary>
    /// For an adapter that runs on ${node} (js-debug, php-debug): the IDE's own Node.js, else one on PATH, else the
    /// strip offers to download it (otherwise only the npm language servers bring it). False: debugging cannot start.
    /// </summary>
    private async Task<bool> EnsureDebugNodeAsync()
    {
        var runtime = new Atoll.Languages.Lsp.NodeRuntime(Path.Combine(SettingsStore.Folder, "runtime", "node"));
        if (runtime.NodePath is not null || DebugLaunch.FindOnPath(OperatingSystem.IsWindows() ? "node.exe" : "node") is not null)
        {
            return true;
        }

        var http = Atoll.Languages.Lsp.VerifiedDownload.Http;
        Atoll.Languages.Lsp.NodeRelease release;
        long? size;
        try
        {
            (release, size) = await Atoll.Languages.Lsp.NodeRuntime.FindLatestAsync(http, System.Threading.CancellationToken.None);
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("debug.node.versionFailed", "Debugging not started: it needs Node.js, and its version could not be found out on nodejs.org: {0}", ex.Message);
            return false;
        }

        var answer = await ShowBanner("debug-node",
            L.T("debug.node.offer", "Debugging needs Node.js. Download Node.js {0}{1} into the IDE's folder?", release.Version, size is { } bytes ? " (≈ " + Megabytes(bytes) + ")" : ""),
            [L.T("tools.install", "Install"), L.T("tools.notNow", "Not Now")]);
        CloseBanner("debug-node", -1);
        if (answer != 0)
        {
            StatusText.Text = L.T("debug.notStarted.tool", "Debugging not started: “{0}” is not installed", "Node.js");
            return false;
        }

        StatusText.Text = L.T("debug.node.downloading", "Downloading Node.js {0}…", release.Version);
        var error = await runtime.InstallAsync(http, release, System.Threading.CancellationToken.None);
        if (error is not null)
        {
            StatusText.Text = L.T("debug.node.failed", "Node.js was not installed: {0}", error);
            return false;
        }

        ApplyToolEnvironment(); // terminals get node, npm, npx too
        return true;
    }

    private async Task ShowDebugCheckAsync(string message)
    {
        var answer = await ShowBanner("debug.check", L.T("debug.notStarted", "Debugging not started: {0}", message),
            [L.T("debug.check.configure", "Edit Debug Configurations")]);
        if (answer == 0)
        {
            await EditDebugConfigurationsAsync();
        }
    }

    /// <summary>Opens .ide/launch.json of the project, creating it from the enabled debuggers' starting configurations first.</summary>
    private async Task EditDebugConfigurationsAsync()
    {
        if (_tree.RootPath is not { } root)
        {
            StatusText.Text = L.T("debug.configurations.noFolder", "Debug configurations live in the project folder: open a folder (Ctrl+O)");
            return;
        }

        var path = LaunchFile.PathOf(root);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var language = _active?.FilePath is { } current ? _languages.LanguageIdFor(current) : null;
            await File.WriteAllTextAsync(path, LaunchFile.Template(_languages.Debuggers, language), new System.Text.UTF8Encoding(false));
        }

        await OpenFileAsync(path, activate: true);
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
                _ = EndDebugSessionAsync(session);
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
        // The exception's message; not a description that only repeats "paused on exception".
        var details = session.ExceptionText is { Length: > 0 } text && !text.StartsWith("Paused on", StringComparison.OrdinalIgnoreCase) ? text : null;
        StatusText.Text = L.T("debug.stopped.status", "{0} · {1}", why, where)
                          + (details is not null ? " · " + details : "")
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
        Button Make(string icon, string name, string tip, Action click, IBrush? color = null)
        {
            var button = new Button { Content = color is null ? IconView.Create(icon, 17) : Icons.View(icon, 17, color) };
            button.Classes.Add("topIcon");
            button.Classes.Add("debugBar");
            Avalonia.Automation.AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) => click();
            return button;
        }

        // One group on a raised plate, so it reads as the debugger's controls: Continue in green (the main
        // action), the steps (dimmed while the program runs: they need a pause), Stop in red, apart.
        _continueButton = Make(Icons.Continue, L.T("debug.continue", "Continue"), L.T("debug.continue.tip", "Continue (F5)"), OnContinueOrPauseClick, ContinueBrush);
        _debugSteps = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 1 };
        _debugSteps.Children.Add(Make(Icons.StepOver, L.T("debug.stepOver", "Step Over"), L.T("debug.stepOver.tip", "Step Over (F10)"), () => _ = _debug?.StepOverAsync()));
        _debugSteps.Children.Add(Make(Icons.StepInto, L.T("debug.stepInto", "Step Into"), L.T("debug.stepInto.tip", "Step Into (F11)"), () => _ = _debug?.StepInAsync()));
        _debugSteps.Children.Add(Make(Icons.StepOut, L.T("debug.stepOut", "Step Out"), L.T("debug.stepOut.tip", "Step Out (Shift+F11)"), () => _ = _debug?.StepOutAsync()));

        Control Divider() => new Border { Classes = { "debugDivider" } };

        var group = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        group.Children.Add(_continueButton);
        group.Children.Add(Divider());
        group.Children.Add(_debugSteps);
        group.Children.Add(Divider());
        group.Children.Add(Make(Icons.Stop, L.T("debug.stop", "Stop"), L.T("debug.stop.tip", "Stop Debugging (Shift+F5)"), StopRunOrDebug, StopBrush));

        _debugBar = new Border { Child = group, Padding = new Thickness(2, 0), IsVisible = false, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        _debugBar.Classes.Add("debugBar");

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
        _continueButton.Content = stopped ? Icons.View(Icons.Continue, 17, ContinueBrush) : IconView.Create(Icons.Pause, 17);
        ToolTip.SetTip(_continueButton, stopped ? L.T("debug.continue.tip", "Continue (F5)") : L.T("debug.pause.tip", "Pause (F6)"));
        Avalonia.Automation.AutomationProperties.SetName(_continueButton, stopped ? L.T("debug.continue", "Continue") : L.T("debug.pause", "Pause"));
        _debugSteps!.IsEnabled = stopped;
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
