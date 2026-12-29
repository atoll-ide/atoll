using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Atoll.App.Common;
using Atoll.App.Terminals;
using Atoll.App.Theme;
using Atoll.Core.Settings;
using Atoll.Core.Terminal;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Integrated terminal: an island under the editor with tabs, one shell per tab.
/// Ctrl+` shows/hides it, Ctrl+Shift+` opens a new tab. While the terminal has focus,
/// shortcuts that shells use themselves (Ctrl+W, Ctrl+S, Ctrl+O) go to the shell.
/// </summary>
public partial class MainWindow
{
    private const double MinTerminalHeight = 90;

    private readonly ObservableCollection<TerminalSession> _terminals = new();
    private readonly Dictionary<string, Color> _terminalColors = new();
    private IReadOnlyList<ShellProfile> _shells = Array.Empty<ShellProfile>();

    /// <summary>Plugins' items of the shell menu ("Claude Code"…), shown under the shells.</summary>
    private readonly List<TerminalLauncher> _terminalLaunchers = new();

    private sealed record TerminalLauncher(string Title, string? ToolTip, Action Open);
    private TerminalSession? _activeTerminal;

    /// <summary>Window shortcuts a shell needs for itself (delete word, XOFF, operate-and-get-next).</summary>
    private bool IsTerminalOpen => TerminalIsland.IsVisible;

    private void InitTerminal()
    {
        _shells = ShellDetector.Detect();
        TerminalTabStrip.ItemsSource = _terminals;
        ShellButton.Flyout = BuildShellMenu();

        AddHandler(KeyDownEvent, OnWindowKeyDownForTerminal, RoutingStrategies.Tunnel);
        Closed += (_, _) =>
        {
            _ = _debug?.StopAsync();
            DisposeTerminals();
        };
        InitTerminalCompletion();
    }

    /// <summary>The tabs of the terminal without a mouse.</summary>
    private void InitTerminalCommands()
    {
        // The keys of the editor's tabs, while the terminal has the focus and there is somewhere to go.
        Func<bool> several = () => _terminals.Count > 1 && IsTerminalFocused();
        Command("terminal.nextTab", L.T("command.terminal.nextTab", "Terminal: Next Tab"), "Ctrl+Tab", () => SwitchTerminal(+1), several);
        Command("terminal.previousTab", L.T("command.terminal.previousTab", "Terminal: Previous Tab"), "Ctrl+Shift+Tab", () => SwitchTerminal(-1), several);
        Command("terminal.close", L.T("command.terminal.close", "Terminal: Close Tab"), "Ctrl+Shift+W", () =>
        {
            if (_activeTerminal is { } session)
            {
                CloseTerminal(session);
            }
        }, IsTerminalFocused);
        Command("terminal.chooseShell", L.T("command.terminal.chooseShell", "Terminal: Choose the Shell…"), null, () =>
        {
            OpenTerminalPanel();
            // After layout: the button has no place on the screen yet when the panel has just opened.
            Dispatcher.UIThread.Post(() => ShellButton.Flyout?.ShowAt(ShellButton), DispatcherPriority.Loaded);
        });
    }

    private void SwitchTerminal(int direction)
    {
        if (_activeTerminal is { } session && _terminals.Count > 1)
        {
            OpenTerminalPanel();
            ActivateTerminal(_terminals[(_terminals.IndexOf(session) + direction + _terminals.Count) % _terminals.Count]);
        }
    }

    private void OnTerminalTabInvoked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is TerminalSession session)
        {
            ActivateTerminal(session);
        }
    }

    // ---------- Show / hide ----------

    private void ToggleTerminal()
    {
        if (IsTerminalOpen)
        {
            HideTerminal();
        }
        else
        {
            ShowTerminal();
        }
    }

    private void OpenTerminalPanel()
    {
        if (IsTerminalOpen)
        {
            return;
        }

        var rows = EditorColumn.RowDefinitions;
        rows[1].Height = new GridLength(4);
        rows[2].Height = new GridLength(Math.Max(MinTerminalHeight, _settings.TerminalHeight));
        rows[2].MinHeight = MinTerminalHeight;
        TerminalSplitter.IsVisible = true;
        TerminalIsland.IsVisible = true;
    }

    private void ShowTerminal()
    {
        OpenTerminalPanel();
        if (_terminals.Count == 0)
        {
            NewTerminal(null);
            return;
        }

        FocusTerminal();
    }

    private void HideTerminal()
    {
        if (!IsTerminalOpen)
        {
            return;
        }

        CloseCompletion();
        var rows = EditorColumn.RowDefinitions;
        _settings.TerminalHeight = rows[2].ActualHeight > 0 ? rows[2].ActualHeight : _settings.TerminalHeight;
        rows[2].MinHeight = 0;
        rows[1].Height = new GridLength(0);
        rows[2].Height = new GridLength(0);
        TerminalSplitter.IsVisible = false;
        TerminalIsland.IsVisible = false;
        SettingsStore.Save(_settings);

        if (_active is { HasEditor: true })
        {
            Editor.TextArea.Focus();
        }
    }

    private void FocusTerminal()
    {
        // After layout: a control that has just become visible cannot take focus yet.
        Dispatcher.UIThread.Post(() => _activeTerminal?.View.Focus(), DispatcherPriority.Loaded);
    }

    // ---------- Tabs ----------

    private void NewTerminal(ShellProfile? profile)
    {
        profile ??= ShellDetector.PickDefault(_shells, _settings.TerminalShell);
        if (profile is null)
        {
            StatusText.Text = L.T("terminal.noShells", "No shell found (PowerShell, cmd, Git Bash, WSL)");
            return;
        }

        OpenTerminalPanel();

        var sameShell = _terminals.Count(t => t.Profile.Id == profile.Id);
        var title = sameShell == 0 ? profile.Name : $"{profile.Name} ({sameShell + 1})";
        var session = new TerminalSession(profile, title);
        session.Exited += OnTerminalExited;
        AttachCompletion(session);
        TerminalHost.Children.Add(session.View);
        AttachSpeech(session);
        _terminals.Add(session);
        ApplyTerminalTheme(session);
        ActivateTerminal(session);

        var folder = _tree.RootPath is { } root && Directory.Exists(root)
            ? root
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _ = session.StartAsync(folder);
    }

    /// <summary>A plugin's program in its own tab (Claude Code...): no shell, no completion.</summary>
    private PluginTerminalTab OpenProgramTerminal(TerminalRequest request)
    {
        var isScript = request.Program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || request.Program.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        var profile = isScript
            ? new ShellProfile(ShellProfile.ProgramPrefix + request.Title, request.Title, Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                new[] { "/d", "/c", request.Program }.Concat(request.Arguments).ToArray(), ShellKind.Cmd)
            : new ShellProfile(ShellProfile.ProgramPrefix + request.Title, request.Title, request.Program, request.Arguments.ToArray(), ShellKind.Cmd);
        var session = new TerminalSession(profile, request.Title);
        var tab = new PluginTerminalTab(this, session);
        session.Exited += OnTerminalExited;
        OpenTerminalPanel();
        TerminalHost.Children.Add(session.View);
        AttachSpeech(session);
        _terminals.Add(session);
        ApplyTerminalTheme(session);
        ActivateTerminal(session);

        var folder = request.WorkingDirectory is { } dir && Directory.Exists(dir) ? dir
            : _tree.RootPath is { } root && Directory.Exists(root) ? root
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _ = session.StartAsync(folder, request.Environment);
        return tab;
    }

    /// <summary>A plugin's handle on its terminal tab.</summary>
    private sealed class PluginTerminalTab : ITerminalTab
    {
        private readonly MainWindow _window;
        private readonly TerminalSession _session;

        public PluginTerminalTab(MainWindow window, TerminalSession session)
        {
            _window = window;
            _session = session;
            session.Exited += (_, code) => Exited?.Invoke(code);
        }

        public bool HasExited => _session.HasExited;

        public event Action<int>? Exited;

        public void Activate()
        {
            if (_window._terminals.Contains(_session))
            {
                _window.OpenTerminalPanel();
                _window.ActivateTerminal(_session);
            }
        }

        public void Close() => _window.CloseTerminal(_session);
    }

    private void ActivateTerminal(TerminalSession session)
    {
        CloseCompletion();
        foreach (var t in _terminals)
        {
            t.IsActive = t == session;
            t.View.IsVisible = t == session;
        }

        if (_activeTerminal != session)
        {
            session.Reader.SkipToEnd();
        }

        _activeTerminal = session;
        ScrollTabIntoView(TerminalTabStrip, session);
        FocusTerminal();
    }

    private void CloseTerminal(TerminalSession session)
    {
        var index = _terminals.IndexOf(session);
        if (index < 0)
        {
            return;
        }

        session.Exited -= OnTerminalExited;
        _terminals.RemoveAt(index);
        TerminalHost.Children.Remove(session.View);
        if (session == _runSession)
        {
            _runSession = null; // closing a run's tab stops the program (Dispose kills it)
            DeleteRunScript();
            UpdateRunButton();
        }

        if (_terminals.Count == 0)
        {
            _activeTerminal = null;
            HideTerminal();
        }
        else if (session == _activeTerminal)
        {
            ActivateTerminal(_terminals[Math.Min(index, _terminals.Count - 1)]);
        }

        session.Dispose(); // last: it tells the tab's plugin, which may open another tab at once
    }

    /// <summary>
    /// "exit" closes the tab, like in VS Code. A shell that failed (non-zero code)
    /// right after start stays open, so its error message can be read.
    /// </summary>
    private void OnTerminalExited(TerminalSession session, int exitCode)
    {
        if (session.Profile.Id == RunProfileId)
        {
            OnRunExited(session, exitCode); // a run's tab stays, with how it ended
            return;
        }

        if (session.Profile.Id == DebugProfileId)
        {
            OnDebugExited(session, exitCode); // so does the debugged program's
            return;
        }

        // A plugin's program that failed keeps its tab, so what it printed can be read.
        var quick = DateTime.UtcNow - session.StartedAt < TimeSpan.FromSeconds(3) || session.Profile.IsProgram;
        if (exitCode == 0 || !quick)
        {
            CloseTerminal(session);
            return;
        }

        session.WriteNotice(L.T("terminal.exited", "The process exited with code {0}", exitCode));
        session.Title = L.T("terminal.exitedTitle", "{0} · exited", session.Profile.Name);
    }

    private void DisposeTerminals()
    {
        var sessions = _terminals.ToList();
        _terminals.Clear();
        foreach (var session in sessions)
        {
            session.Exited -= OnTerminalExited;
            session.Dispose();
        }
    }

    private MenuFlyout BuildShellMenu()
    {
        var menu = new MenuFlyout();
        if (_shells.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = L.T("terminal.noShellsMenu", "No shells found"), IsEnabled = false });
        }

        foreach (var shell in _shells)
        {
            var item = new MenuItem { Header = shell.Name, Tag = shell };
            ToolTip.SetTip(item, shell.Path);
            item.Click += (_, _) =>
            {
                // The chosen shell becomes the default for new tabs and Ctrl+`.
                _settings.TerminalShell = shell.Id;
                SettingsStore.Save(_settings);
                UpdateShellMenuChecks(menu);
                NewTerminal(shell);
            };
            menu.Items.Add(item);
        }

        if (_terminalLaunchers.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var launcher in _terminalLaunchers)
            {
                var item = new MenuItem { Header = launcher.Title };
                if (launcher.ToolTip is { } tip)
                {
                    ToolTip.SetTip(item, tip);
                }

                item.Click += (_, _) => launcher.Open();
                menu.Items.Add(item);
            }
        }

        UpdateShellMenuChecks(menu);
        return menu;
    }

    private IDisposable AddTerminalLauncher(string title, string? toolTip, Action open)
    {
        var launcher = new TerminalLauncher(title, toolTip, open);
        _terminalLaunchers.Add(launcher);
        ShellButton.Flyout = BuildShellMenu();
        return new ActionDisposable(() =>
        {
            _terminalLaunchers.Remove(launcher);
            ShellButton.Flyout = BuildShellMenu();
        });
    }

    private void UpdateShellMenuChecks(MenuFlyout menu)
    {
        var current = ShellDetector.PickDefault(_shells, _settings.TerminalShell);
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            var isDefault = item.Tag is ShellProfile p && p.Id == current?.Id;
            item.Icon = isDefault
                ? Atoll.App.UI.IconView.Create(Atoll.Sdk.UI.Icons.Check, 14)
                : null;
        }
    }

    // ---------- UI events ----------

    private void OnNewTerminalClick(object? sender, RoutedEventArgs e) => NewTerminal(null);

    private void OnHideTerminalClick(object? sender, RoutedEventArgs e) => HideTerminal();

    private void OnTerminalTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not TerminalSession session)
        {
            return;
        }

        if (e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed)
        {
            CloseTerminal(session);
        }
        else
        {
            ActivateTerminal(session);
        }

        e.Handled = true;
    }

    private void OnTerminalTabCloseClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is TerminalSession session)
        {
            CloseTerminal(session);
        }

        e.Handled = true;
    }

    // ---------- Keys ----------

    private bool IsTerminalFocused()
    {
        return FocusManager?.GetFocusedElement() is Visual focused
               && (focused == TerminalHost || TerminalHost.IsVisualAncestorOf(focused));
    }

    private void OnWindowKeyDownForTerminal(object? sender, KeyEventArgs e)
    {
        if (!IsTerminalFocused() || _activeTerminal is not { } session)
        {
            return;
        }

        if (HandleCompletionKey(e))
        {
            e.Handled = true;
            return;
        }

        var ctrl = e.KeyModifiers == KeyModifiers.Control;
        var ctrlShift = e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift);

        // Copy like Windows Terminal: Ctrl+C copies when something is selected, otherwise it is ^C.
        if ((ctrl && e.Key == Key.C && session.View.HasSelection) || (ctrlShift && e.Key == Key.C))
        {
            _ = session.View.CopySelectionAsync();
            e.Handled = true;
        }
        else if ((ctrl || ctrlShift) && e.Key == Key.V)
        {
            _ = session.View.PasteFromClipboardAsync();
            e.Handled = true;
        }
    }

    // ---------- Theme ----------

    /// <summary>ANSI palette and default colors from the current theme; resources only change when a color does.</summary>
    private void ApplyTerminalPalette(DerivedPalette p)
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        var colors = TerminalPalette.Build(p);
        var changed = false;
        for (var i = 0; i < colors.Length; i++)
        {
            var key = $"SvcSystems.UI.TerminalColor{i}";
            if (_terminalColors.TryGetValue(key, out var old) && old == colors[i])
            {
                continue;
            }

            _terminalColors[key] = colors[i];
            app.Resources[key] = new SolidColorBrush(colors[i]);
            changed = true;
        }

        foreach (var session in _terminals)
        {
            ApplyTerminalTheme(session);
            if (changed)
            {
                // The control does not watch resources: without this the old colors stay on screen.
                session.RefreshColors();
            }
        }
    }

    private void ApplyTerminalTheme(TerminalSession session)
    {
        if (_palette is not { } p)
        {
            return;
        }

        session.View.Background = Brushes.Transparent;
        session.View.CaretBrush = new SolidColorBrush(p.Accent);
        session.View.SelectionBrush = new SolidColorBrush(p.Selection);
    }
}
