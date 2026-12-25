using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Debugging;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>
/// The Debug panel: what the stopped program holds (variables of the current frame, watch expressions),
/// how it got there (the call stack), the breakpoints of every file, and a console for the debugger's
/// messages and for evaluating expressions. It reads everything from the session when the program stops;
/// children of a variable are asked for only when it is opened, and opened variables stay open at the next stop.
/// </summary>
public sealed class DebugPanel : DockPanel
{
    private const int MaxChildren = 300;
    private const int MaxConsoleLines = 2000;

    private readonly BreakpointStore _breakpoints;
    private readonly Action<string, int> _open;
    private readonly List<string> _watches;
    private readonly Action _watchesChanged;
    private readonly Action<IReadOnlyList<string>> _setExceptionFilters;
    private readonly StackPanel _exceptionRows = new() { Margin = new Thickness(0, 0, 0, 4) };

    private readonly TextBlock _state = new() { Margin = new Thickness(12, 2, 12, 6), TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _variables = new();
    private readonly StackPanel _watchRows = new();
    private readonly StackPanel _frames = new();
    private readonly StackPanel _breakpointRows = new();
    private readonly SelectableTextBlock _console = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 4, 10, 4) };
    private readonly ScrollViewer _consoleScroll;
    private readonly TextBox _input = new() { Classes = { "sideInput" } };
    private readonly List<string> _consoleLines = new();
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal) { "scope:0" };
    private readonly List<string> _history = new();
    private int _historyIndex;

    private DebugSession? _session;
    private int _version;

    public DebugPanel(BreakpointStore breakpoints, Action<string, int> open, List<string> watches, Action watchesChanged,
        Action<IReadOnlyList<string>> setExceptionFilters)
    {
        _setExceptionFilters = setExceptionFilters;
        _breakpoints = breakpoints;
        _open = open;
        _watches = watches;
        _watchesChanged = watchesChanged;

        _state.Classes.Add("caption");
        DockPanel.SetDock(_state, Dock.Top);
        Children.Add(_state);

        // The console at the bottom: the debugger's messages, the results of what is typed below.
        _consoleScroll = new ScrollViewer { Content = _console, Height = 150 };
        _input.PlaceholderText = L.T("debugPanel.console.input", "Evaluate an expression (Enter)");
        _input.Margin = new Thickness(8, 4, 8, 8);
        _input.KeyDown += OnInputKeyDown;
        var console = new DockPanel();
        DockPanel.SetDock(_input, Dock.Bottom);
        console.Children.Add(_input);
        console.Children.Add(_consoleScroll);
        var consoleSection = Section(L.T("debugPanel.console", "Console"), console, null);
        DockPanel.SetDock(consoleSection, Dock.Bottom);
        Children.Add(consoleSection);

        var watchInput = new TextBox { Classes = { "sideInput" }, PlaceholderText = L.T("debugPanel.watch.add", "Add an expression to watch (Enter)"), Margin = new Thickness(8, 2, 8, 4) };
        watchInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && watchInput.Text?.Trim() is { Length: > 0 } expression)
            {
                e.Handled = true;
                _watches.Add(expression);
                _watchesChanged();
                watchInput.Text = "";
                _ = RefreshWatchesAsync(_version);
            }
        };
        var watch = new StackPanel();
        watch.Children.Add(_watchRows);
        watch.Children.Add(watchInput);

        var removeAll = new Button { Content = L.T("debugPanel.breakpoints.removeAll", "Remove All") };
        removeAll.Classes.Add("flat");
        removeAll.Classes.Add("small");
        removeAll.FontSize = 12;
        removeAll.Bind(Button.ForegroundProperty, this.GetResourceObservable("Ide.TextMuted"));
        removeAll.Click += (_, _) => _breakpoints.Clear();

        var sections = new StackPanel { Spacing = 2 };
        sections.Children.Add(Section(L.T("debugPanel.variables", "Variables"), _variables, null));
        sections.Children.Add(Section(L.T("debugPanel.watch", "Watch"), watch, null));
        sections.Children.Add(Section(L.T("debugPanel.callStack", "Call Stack"), _frames, null));
        var breakpointsAndExceptions = new StackPanel();
        breakpointsAndExceptions.Children.Add(_exceptionRows);
        breakpointsAndExceptions.Children.Add(_breakpointRows);
        sections.Children.Add(Section(L.T("debugPanel.breakpoints", "Breakpoints"), breakpointsAndExceptions, removeAll));
        Children.Add(new ScrollViewer { Content = sections, Padding = new Thickness(0, 0, 0, 8) });

        breakpoints.Changed += _ => Avalonia.Threading.Dispatcher.UIThread.Post(ShowBreakpoints);
        breakpoints.StatesChanged += _ => Avalonia.Threading.Dispatcher.UIThread.Post(ShowBreakpoints);
        Show(null);
        ShowBreakpoints();
    }

    /// <summary>The editor's font: values and expressions are code.</summary>
    public FontFamily CodeFont { get; set; } = FontFamily.Default;

    /// <summary>The session changed state (or there is none): everything that depends on it is read again.</summary>
    public void Show(DebugSession? session)
    {
        _session = session;
        var version = ++_version;
        _variables.Children.Clear();
        _frames.Children.Clear();

        ShowExceptionFilters(session);
        var state = session?.State ?? DebugState.Ended;
        _state.Text = state switch
        {
            DebugState.Starting => L.T("debugPanel.state.starting", "Starting {0}…", session!.Name),
            DebugState.Running => L.T("debugPanel.state.running", "{0} is running · F6 — pause", session!.Name),
            DebugState.Stopped => L.T("debugPanel.state.stopped", "{0} is paused", session!.Name),
            _ => L.T("debugPanel.state.none", "Not debugging. Set a breakpoint (F9) in a file and press F5."),
        };

        if (state != DebugState.Stopped)
        {
            _variables.Children.Add(Hint(state == DebugState.Ended
                ? L.T("debugPanel.variables.none", "Variables show when the program is paused.")
                : L.T("debugPanel.variables.running", "The program is running.")));
            ShowWatchesWithout();
            return;
        }

        ShowFrames(session!);
        _ = RefreshVariablesAsync(version);
        _ = RefreshWatchesAsync(version);
    }

    /// <summary>Text from the debugger (not the program's own output, which goes to its terminal).</summary>
    public void AppendOutput(string text, string? category)
    {
        foreach (var line in DebugConsoleText.Plain(text).Replace("\r\n", "\n").TrimEnd('\n').Split('\n'))
        {
            _consoleLines.Add(category == "stderr" ? "! " + line : line);
        }

        if (_consoleLines.Count > MaxConsoleLines)
        {
            _consoleLines.RemoveRange(0, _consoleLines.Count - MaxConsoleLines);
        }

        _console.Text = string.Join('\n', _consoleLines);
        _consoleScroll.ScrollToEnd();
    }

    // ---------- Variables ----------

    private async Task RefreshVariablesAsync(int version)
    {
        if (_session?.CurrentFrame is not { } frame)
        {
            return;
        }

        IReadOnlyList<DapScope> scopes;
        try
        {
            scopes = await _session.Client.ScopesAsync(frame.Id);
        }
        catch (DapException ex)
        {
            if (version == _version)
            {
                _variables.Children.Add(Hint(ex.Message));
            }

            return;
        }

        if (version != _version)
        {
            return;
        }

        for (var i = 0; i < scopes.Count; i++)
        {
            var scope = scopes[i];
            // Locals (the first scope) are open; expensive ones (globals of a big module) only on request.
            var key = "scope:" + (i == 0 ? "0" : scope.Name);
            await AddNodeAsync(_variables, key, scope.Name, null, null, scope.VariablesReference, depth: 0, version, isScope: true);
        }
    }

    /// <summary>A row of the tree; when it has children and is open, they are read and added under it.</summary>
    private async Task AddNodeAsync(StackPanel parent, string key, string name, string? value, string? type, int reference, int depth,
        int version, bool isScope = false)
    {
        if (version != _version)
        {
            return; // the program moved on (or the panel was redrawn) while this was being read
        }

        var children = new StackPanel { IsVisible = false };
        var open = reference > 0 && _expanded.Contains(key);
        var row = NodeRow(name, value, type, reference > 0, open, depth, isScope);
        parent.Children.Add(row.Control);
        parent.Children.Add(children);

        var loaded = false;
        async Task LoadAsync()
        {
            if (loaded)
            {
                return;
            }

            loaded = true;
            await AddChildrenAsync(children, key, reference, depth + 1, version);
        }

        row.Toggle = async () =>
        {
            var nowOpen = !children.IsVisible;
            children.IsVisible = nowOpen;
            row.SetOpen(nowOpen);
            if (nowOpen)
            {
                _expanded.Add(key);
                await LoadAsync();
            }
            else
            {
                _expanded.Remove(key);
            }
        };

        if (open)
        {
            children.IsVisible = true;
            await LoadAsync();
        }
    }

    private async Task AddChildrenAsync(StackPanel container, string parentKey, int reference, int depth, int version)
    {
        if (_session is null)
        {
            return;
        }

        IReadOnlyList<DapVariable> variables;
        try
        {
            variables = await _session.Client.VariablesAsync(reference, start: null, count: null);
        }
        catch (DapException ex)
        {
            container.Children.Add(Hint(ex.Message, depth));
            return;
        }

        if (version != _version)
        {
            return;
        }

        if (variables.Count == 0)
        {
            container.Children.Add(Hint(L.T("debugPanel.variables.empty", "(empty)"), depth));
        }

        foreach (var variable in variables.Take(MaxChildren))
        {
            if (version != _version)
            {
                return;
            }

            await AddNodeAsync(container, parentKey + "/" + variable.Name, variable.Name, variable.Value, variable.Type, variable.VariablesReference, depth, version);
        }

        if (variables.Count > MaxChildren)
        {
            container.Children.Add(Hint(L.T("debugPanel.variables.more", "… {0} more", variables.Count - MaxChildren), depth));
        }
    }

    private sealed class Node
    {
        public required Control Control { get; init; }
        public required Action<bool> SetOpen { get; init; }
        public Func<Task>? Toggle { get; set; }
    }

    private Node NodeRow(string name, string? value, string? type, bool expandable, bool open, int depth, bool isScope)
    {
        var chevron = new ContentControl { Width = 14, VerticalAlignment = VerticalAlignment.Center };
        void SetOpen(bool now) => chevron.Content = expandable ? Icons.Folding(now, 9) : null;
        SetOpen(open);

        var text = new SelectableTextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (isScope)
        {
            text.Text = name;
            text.FontWeight = FontWeight.SemiBold;
        }
        else
        {
            text.FontFamily = CodeFont;
            text.Inlines!.Add(new Avalonia.Controls.Documents.Run(name) { Foreground = Brush("Ide.Accent") });
            if (value is { Length: > 0 })
            {
                text.Inlines.Add(new Avalonia.Controls.Documents.Run(" = "));
                text.Inlines.Add(new Avalonia.Controls.Documents.Run(value));
            }
        }

        if (!isScope)
        {
            ToolTip.SetTip(text, type is { Length: > 0 } ? $"{type}\n{value}" : value);
        }

        var row = new DockPanel { Margin = new Thickness(8 + depth * 14, 1, 8, 1), Background = Brushes.Transparent };
        DockPanel.SetDock(chevron, Dock.Left);
        row.Children.Add(chevron);
        row.Children.Add(text);
        var node = new Node { Control = row, SetOpen = SetOpen };
        if (expandable)
        {
            row.Cursor = new Cursor(StandardCursorType.Hand);
            row.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed && e.ClickCount == 1 && node.Toggle is { } toggle)
                {
                    _ = toggle();
                }
            };
        }

        return node;
    }

    // ---------- Watch ----------

    private void ShowWatchesWithout()
    {
        _watchRows.Children.Clear();
        for (var i = 0; i < _watches.Count; i++)
        {
            _watchRows.Children.Add(WatchRow(i, null));
        }
    }

    private async Task RefreshWatchesAsync(int version)
    {
        if (_session is not { State: DebugState.Stopped } session)
        {
            ShowWatchesWithout();
            return;
        }

        if (_watches.Count == 0)
        {
            _watchRows.Children.Clear();
        }

        for (var i = 0; i < _watches.Count; i++)
        {
            var expression = _watches[i];
            DapEvaluateResult? result = null;
            string? error = null;
            try
            {
                result = await session.Client.EvaluateAsync(expression, session.CurrentFrame?.Id, "watch");
            }
            catch (DapException ex)
            {
                error = ex.Message;
            }

            if (version != _version)
            {
                return;
            }

            if (i == 0)
            {
                _watchRows.Children.Clear(); // cleared here, not before the first await: two refreshes must not both add rows
            }

            if (result is { VariablesReference: > 0 })
            {
                var holder = new StackPanel();
                _watchRows.Children.Add(holder);
                var index = i;
                await AddNodeAsync(holder, "watch:" + expression, expression, result.Result, result.Type, result.VariablesReference, 0, version);
                AttachRemove(holder.Children[0], index);
            }
            else
            {
                _watchRows.Children.Add(WatchRow(i, error ?? result?.Result));
            }
        }
    }

    private Control WatchRow(int index, string? value)
    {
        var text = new SelectableTextBlock { FontFamily = CodeFont, TextTrimming = TextTrimming.CharacterEllipsis };
        text.Inlines!.Add(new Avalonia.Controls.Documents.Run(_watches[index]) { Foreground = Brush("Ide.Accent") });
        text.Inlines.Add(new Avalonia.Controls.Documents.Run(" = "));
        var result = new Avalonia.Controls.Documents.Run(value ?? L.T("debugPanel.watch.notAvailable", "not available"));
        if (value is null && Brush("Ide.TextMuted") is { } muted)
        {
            result.Foreground = muted; // a null brush would hide the text
        }

        text.Inlines.Add(result);
        var row = new DockPanel { Margin = new Thickness(22, 1, 8, 1), Background = Brushes.Transparent };
        row.Children.Add(text);
        AttachRemove(row, index);
        return row;
    }

    /// <summary>A small × at the end of a watch row removes the expression.</summary>
    private void AttachRemove(Control row, int index)
    {
        if (row is not DockPanel panel)
        {
            return;
        }

        var remove = new Button { Content = Icons.View(Icons.Close, 11), Padding = new Thickness(3), Opacity = 0.7, Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        remove.Classes.Add("icon");
        ToolTip.SetTip(remove, L.T("debugPanel.watch.remove", "Remove the expression"));
        remove.Click += (_, _) =>
        {
            if (index < _watches.Count)
            {
                _watches.RemoveAt(index);
                _watchesChanged();
                _ = RefreshWatchesAsync(_version);
            }
        };
        DockPanel.SetDock(remove, Dock.Right);
        panel.Children.Insert(0, remove);
    }

    // ---------- Call stack ----------

    private void ShowFrames(DebugSession session)
    {
        if (session.Frames.Count == 0)
        {
            _frames.Children.Add(Hint(L.T("debugPanel.callStack.none", "No frames.")));
            return;
        }

        foreach (var frame in session.Frames)
        {
            var current = ReferenceEquals(frame, session.CurrentFrame);
            var where = frame.Source?.Path is { } path ? $"{Path.GetFileName(path)}:{frame.Line}" : frame.Source?.Name ?? "";
            var name = new TextBlock { Text = frame.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = current ? FontWeight.SemiBold : FontWeight.Normal };
            var place = new TextBlock { Text = where, Margin = new Thickness(8, 0, 0, 0) };
            place.Classes.Add("caption");
            var row = new DockPanel
            {
                Margin = new Thickness(4, 0, 4, 0),
                Background = current ? Brush("Ide.AccentSoft") ?? Brushes.Transparent : Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            var inner = new DockPanel { Margin = new Thickness(18, 3, 8, 3) };
            DockPanel.SetDock(place, Dock.Right);
            inner.Children.Add(place);
            inner.Children.Add(name);
            row.Children.Add(inner);
            ToolTip.SetTip(row, frame.Source?.Path);
            row.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
                {
                    session.SelectFrame(frame);
                }
            };
            _frames.Children.Add(row);
        }
    }

    // ---------- Breakpoints ----------

    /// <summary>
    /// The debugger's exception switches ("Raised Exceptions", "Uncaught Exceptions"), above the breakpoints;
    /// known only during a session (the debugger names them).
    /// </summary>
    private void ShowExceptionFilters(DebugSession? session)
    {
        _exceptionRows.Children.Clear();
        if (session is null || session.State == DebugState.Ended)
        {
            return;
        }

        foreach (var filter in session.OfferedExceptionFilters)
        {
            var on = session.ExceptionFilters.Contains(filter.Filter);
            var row = ExceptionRow(filter.Label.Length > 0 ? filter.Label : filter.Filter, on);
            if (filter.Description is { Length: > 0 } description)
            {
                ToolTip.SetTip(row, description);
            }

            row.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
                {
                    return;
                }

                e.Handled = true;
                var filters = session.ExceptionFilters.Where(f => f != filter.Filter).ToList();
                if (!on)
                {
                    filters.Add(filter.Filter);
                }

                _setExceptionFilters(filters);
                ShowExceptionFilters(session);
            };
            _exceptionRows.Children.Add(row);
        }
    }

    /// <summary>
    /// A switch the size of a breakpoint row: a small square (filled with a tick when on) where the
    /// breakpoints have their dot, then the name; the whole row is clickable.
    /// </summary>
    private Control ExceptionRow(string label, bool on)
    {
        var box = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(3),
            BorderThickness = new Thickness(1.5),
            Margin = new Thickness(3, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (on)
        {
            box.Bind(Border.BackgroundProperty, this.GetResourceObservable("Ide.Accent"));
            box.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Ide.Accent"));
            box.Child = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 2,5.5 L 4.5,8 L 9,3"),
                Stroke = Brushes.White,
                StrokeThickness = 1.6,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Margin = new Thickness(-0.5, -0.5, 0, 0),
            };
        }
        else
        {
            box.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Ide.TextMuted"));
        }

        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (!on)
        {
            text.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Ide.TextMuted"));
        }

        var row = new DockPanel { Margin = new Thickness(14, 2, 8, 2), MinHeight = 20, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        DockPanel.SetDock(box, Dock.Left);
        row.Children.Add(box);
        row.Children.Add(text);
        return row;
    }

    private void ShowBreakpoints()
    {
        _breakpointRows.Children.Clear();
        var any = false;
        foreach (var file in _breakpoints.Files.OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
        {
            foreach (var breakpoint in _breakpoints.For(file))
            {
                any = true;
                _breakpointRows.Children.Add(BreakpointRow(file, breakpoint));
            }
        }

        if (!any)
        {
            _breakpointRows.Children.Add(Hint(L.T("debugPanel.breakpoints.none", "No breakpoints. F9 or a click left of the line numbers sets one.")));
        }
    }

    private Control BreakpointRow(string file, Breakpoint breakpoint)
    {
        // The same dot as in the margin: red when on, grey when off (a ring: the debugger could not bind it); a click switches it.
        var color = breakpoint.Enabled ? Color.Parse("#E51400") : Color.Parse("#848484");
        var check = new Border
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Background = breakpoint.State == BreakpointState.Unverified ? Brushes.Transparent : new SolidColorBrush(color),
            BorderBrush = new SolidColorBrush(color),
            BorderThickness = new Thickness(1.5),
            Margin = new Thickness(4, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(check, breakpoint.Enabled ? L.T("debug.breakpoint.disable", "Disable Breakpoint") : L.T("debug.breakpoint.enable", "Enable Breakpoint"));
        check.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            var copy = breakpoint.Copy();
            copy.Enabled = !breakpoint.Enabled;
            _breakpoints.Set(file, copy);
        };

        var label = new TextBlock { Text = $"{Path.GetFileName(file)}:{breakpoint.Line}", VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var details = new TextBlock
        {
            Text = breakpoint.State == BreakpointState.Unverified ? breakpoint.Message ?? L.T("debugPanel.breakpoints.unverified", "not bound") : breakpoint.Condition ?? breakpoint.LogMessage ?? "",
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        details.Classes.Add("caption");

        var remove = new Button { Content = Icons.View(Icons.Close, 11), Padding = new Thickness(3), Opacity = 0.7, Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        remove.Classes.Add("icon");
        ToolTip.SetTip(remove, L.T("debug.breakpoint.remove", "Remove Breakpoint"));
        remove.Click += (_, _) => _breakpoints.Remove(file, breakpoint.Line);

        var row = new DockPanel { Margin = new Thickness(14, 2, 8, 2), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        DockPanel.SetDock(check, Dock.Left);
        DockPanel.SetDock(remove, Dock.Right);
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(check);
        row.Children.Add(remove);
        row.Children.Add(label);
        row.Children.Add(details);
        ToolTip.SetTip(label, file);
        label.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(label).Properties.IsLeftButtonPressed)
            {
                _open(file, breakpoint.Line);
            }
        };
        return row;
    }

    // ---------- Console ----------

    private async void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down && _history.Count > 0)
        {
            e.Handled = true;
            _historyIndex = Math.Clamp(_historyIndex + (e.Key == Key.Up ? -1 : 1), 0, _history.Count);
            _input.Text = _historyIndex < _history.Count ? _history[_historyIndex] : "";
            _input.CaretIndex = _input.Text.Length;
            return;
        }

        if (e.Key != Key.Enter || _input.Text?.Trim() is not { Length: > 0 } expression)
        {
            return;
        }

        e.Handled = true;
        _input.Text = "";
        _history.Remove(expression);
        _history.Add(expression);
        _historyIndex = _history.Count;
        AppendOutput("> " + expression, "input");
        if (_session is not { State: not DebugState.Ended } session)
        {
            AppendOutput(L.T("debugPanel.console.noSession", "Start debugging (F5) to evaluate expressions."), "stderr");
            return;
        }

        try
        {
            var result = await session.Client.EvaluateAsync(expression, session.State == DebugState.Stopped ? session.CurrentFrame?.Id : null, "repl");
            AppendOutput(result.Result, "result");
            if (result.VariablesReference > 0)
            {
                // A structure: its parts go into the Watch-like tree is overkill here; the first level is printed.
                var parts = await session.Client.VariablesAsync(result.VariablesReference, start: null, count: null);
                foreach (var part in parts.Where(p => p.Value.Length > 0).Take(50)) // without debugpy's groups ("special variables")
                {
                    AppendOutput($"  {part.Name} = {part.Value}", "result");
                }
            }
        }
        catch (DapException ex)
        {
            AppendOutput(ex.Message, "stderr");
        }
    }

    // ---------- Pieces ----------

    /// <summary>A section with a title that folds it; <paramref name="action"/> sits on the right of the title.</summary>
    private Control Section(string title, Control content, Control? action)
    {
        var chevron = new ContentControl { Content = Icons.Folding(true, 9), Width = 14, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = title.ToUpperInvariant(), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        label.Classes.Add("caption");
        var header = new DockPanel { Margin = new Thickness(6, 8, 8, 2), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        DockPanel.SetDock(chevron, Dock.Left);
        header.Children.Add(chevron);
        if (action is not null)
        {
            DockPanel.SetDock(action, Dock.Right);
            header.Children.Add(action);
        }

        header.Children.Add(label);
        header.PointerPressed += (_, e) =>
        {
            if (e.Source is not Button && e.GetCurrentPoint(header).Properties.IsLeftButtonPressed)
            {
                content.IsVisible = !content.IsVisible;
                chevron.Content = Icons.Folding(content.IsVisible, 9);
            }
        };

        var section = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        section.Children.Add(header);
        section.Children.Add(content);
        return section;
    }

    private static TextBlock Hint(string text, int depth = 0)
    {
        var hint = new TextBlock { Text = text, Margin = new Thickness(22 + depth * 14, 2, 10, 2), TextWrapping = TextWrapping.Wrap };
        hint.Classes.Add("caption");
        return hint;
    }

    private IBrush? Brush(string key) => this.TryFindResource(key, out var value) && value is IBrush brush ? brush : null;
}
