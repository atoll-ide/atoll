using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Atoll.App.Common;
using Atoll.App.Editor;
using Atoll.App.Workspace;
using Atoll.Core.Settings;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Main window. Split into partial files by area:
/// this file (window chrome, shortcuts, status bar), MainWindow.Files.cs (tree, tabs, open/save)
/// MainWindow.Theme.cs (applying the theme), MainWindow.Terminal.cs (terminal island),
/// MainWindow.Plugins.cs (loading plugins and the API they use) and others by area.
/// </summary>
public partial class MainWindow : Window
{
    private readonly FileTree _tree = new();
    private readonly ObservableCollection<EditorTab> _tabs = new();
    private readonly AppSettings _settings;

    private readonly EditorService _editorService = new();

    /// <summary>The startup time, for Settings → About.</summary>
    private string _startedIn = "";

    public MainWindow()
    {
        InitializeComponent();

        _settings = Startup.Settings;
        InitPlacement();

        // An error in drawing or in an event handler must not close the IDE with unsaved files:
        // it is logged and the IDE goes on (AvaloniaEdit's next layout pass usually works).
        Dispatcher.UIThread.UnhandledException += OnUnhandledException;

        _editorService.Error += ex => StatusText.Text = L.T("status.pluginError", "Plugin error: {0}", ex.Message);
        InitEditorGroups();

        FileList.ItemsSource = _tree.Rows;
        InitTreeMarks();
        Activated += (_, _) => OnWindowActivatedRefreshTree();
        Closed += (_, _) => _folderWatcher?.Dispose();

        InitCommands();
        InitTheme();
        InitPalette();
        InitSearch();
        InitSidePanels();
        InitTopBar();
        InitFocus();
        InitEditorSettings();
        InitTabMenu();
        InitMultiCursor();
        InitFind();
        InitTerminal();
        InitShortcuts();
        InitNavigation();
        InitPanes();
        InitLanguageFeatures();
        InitPlugins();
        InitBackups();
        InitHistory();
        InitFileOperations();
        InitGroupCommands();
        InitTabDrag();
        InitFileDrop();
        InitProblems();
        InitCsvTables();
        WireEditorView(_group);

        // Tunnel: the wheel reaches us before the scroll presenter inside, which only scrolls sideways
        // for a horizontal swipe.
        TerminalTabScroll.AddHandler(PointerWheelChangedEvent, OnTabStripWheel, RoutingStrategies.Tunnel);


        Opened += async (_, _) =>
        {
            await RestoreSessionAsync();
            var startMs = Program.StartupClock.ElapsedMilliseconds;
            StartupSpeed.LeaveToSystem();
            var restored = await RestoreBackupsAsync();
            ShowWelcomeIfFirstRun();
            OfferUiLanguagePack();
            InitWindows();
            ScheduleUpdateCheck();
            _startedIn = L.T("about.started", "Started in {0} ms, plugins — {1} ms of it", startMs, _pluginsStartMs);
            StatusText.Text = restored > 0
                ? L.Plural("status.restoredBackups", restored,
                    "Unsaved edits restored after a crash: {0} file — it is not saved, save what you need",
                    "Unsaved edits restored after a crash: {0} files — they are not saved, save what you need")
                : L.T("status.idle", "Ready");
        };

        UpdateView();
    }

    // ---------- Errors ----------

    private readonly ErrorLog _errorLog = new();

    private void OnUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var context = _active?.FilePath ?? _active?.Title ?? "no tab";
        // Too many errors in a row: something is broken for good, let it end instead of freezing.
        e.Handled = _errorLog.Record(e.Exception, $"active: {context}", DateTime.Now);
        if (e.Handled && StatusText is not null)
        {
            StatusText.Text = L.T("status.internalError", "Internal error ({0}) logged to {1}; work goes on", e.Exception.GetType().Name, _errorLog.FilePath);
        }
    }

    // ---------- Window chrome (our own title bar) ----------

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Buttons mark their presses as handled, so this only runs on empty parts of the bar.
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && (source is Button || source.FindAncestorOfType<Button>() is not null))
        {
            return;
        }

        ToggleMaximize();
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximize();

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && MaximizeIcon is not null)
        {
            // Two overlapping squares when maximized ("restore"), one square otherwise.
            MaximizeIcon.Data = Geometry.Parse(WindowState == WindowState.Maximized
                ? "M 2.5,0.5 L 9.5,0.5 L 9.5,7.5 M 0.5,2.5 L 7.5,2.5 L 7.5,9.5 L 0.5,9.5 Z"
                : "M 0.5,0.5 L 9.5,0.5 L 9.5,9.5 L 0.5,9.5 Z");
        }
    }

    // ---------- Shortcuts ----------

    private void InitShortcuts()
    {
        Func<bool> editorOpen = () => _active is { HasEditor: true } && !PaletteLayer.IsVisible;
        Command("file.openFolder", L.T("command.file.openFolder", "Open Folder…"), "Ctrl+O", () => _ = PickFolderAsync());
        Command("file.openFile", L.T("command.file.openFile", "Open File…"), "Ctrl+Shift+O", () => _ = PickFileAsync());
        Command("file.save", L.T("command.file.save", "Save"), "Ctrl+S", () => _ = SaveActiveAsync());
        Command("file.saveAll", L.T("command.file.saveAll", "Save All"), "Ctrl+Alt+S", () => _ = SaveAllAsync());
        Command("palette.files", L.T("command.palette.files", "Go to File"), "Ctrl+P", () => OpenPalette(""));
        Command("palette.commands", L.T("command.palette.commands", "Command Palette"), "Ctrl+Shift+P", () => OpenPalette(CommandPrefix), palette: false);
        Command("search.inFiles", L.T("command.search.inFiles", "Find in Files"), "Ctrl+Shift+F", OpenProjectSearch);
        Command("find.inFile", L.T("command.find.inFile", "Find in File"), "Ctrl+F", () => OpenFileSearch(replace: false), () => editorOpen() || (SettingsSearch is not null && !PaletteLayer.IsVisible));
        Command("find.replace", L.T("command.find.replace", "Replace in File"), "Ctrl+H", () => OpenFileSearch(replace: true), editorOpen);
        Command("tabs.close", L.T("command.tabs.close", "Close Tab"), "Ctrl+W", () =>
        {
            if (_active is not null) _ = CloseTabAsync(_active);
        });
        Command("tabs.closeAll", L.T("command.tabs.closeAll", "Close All Tabs"), null, () => _ = CloseAllTabsAsync());
        Command("tabs.next", L.T("command.tabs.next", "Next Tab"), "Ctrl+Tab", () => SwitchTab(+1));
        Command("tabs.previous", L.T("command.tabs.previous", "Previous Tab"), "Ctrl+Shift+Tab", () => SwitchTab(-1));
        Command("editor.lineComment", L.T("command.editor.lineComment", "Toggle Line Comment"), "Ctrl+/|Ctrl+Num/", ToggleLineComment);
        Command("editor.blockComment", L.T("command.editor.blockComment", "Toggle Block Comment"), "Shift+Alt+A", ToggleBlockComment);
        Command("terminal.toggle", L.T("command.terminal.toggle", "Terminal: Show / Hide"), "Ctrl+`", ToggleTerminal);
        Command("terminal.new", L.T("command.terminal.new", "Terminal: New Tab"), "Ctrl+Shift+`", () => NewTerminal(null));
        InitTerminalCommands();
        InitRun();
        InitDebug();
        InitTrust();
        InitTerminalSpeech();
        InitWindowCommands();
        Command("tree.refresh", L.T("command.tree.refresh", "Refresh File Tree"), null, RefreshTree);
        Command("tree.collapseAll", L.T("command.tree.collapseAll", "Collapse All Folders"), null, CollapseTree);
        Command("settings.open", L.T("command.settings.open", "Settings"), "Ctrl+,", () => OpenSettings(_settingsView?.Current ?? AppearanceSection));
        Command("settings.appearance", L.T("command.settings.appearance", "Appearance"), null, () => OpenSettings(AppearanceSection));
        Command("settings.editor", L.T("command.settings.editor", "Editor Settings"), null, () => OpenSettings(EditorSection));
        Command("settings.keys", L.T("command.settings.keys", "Keyboard Shortcuts"), null, () => OpenSettings(KeysSection));
        Command("settings.plugins", L.T("command.settings.plugins", "Plugins: Enable or Disable"), null, OpenPluginsPage);
        Command("plugins.bundles", L.T("command.plugins.bundles", "Plugins: Bundles — What Do You Work On?"), null, OpenWelcome);
        Command("settings.tools", L.T("command.settings.tools", "Tools: Compilers, SDKs, Programs"), null, OpenToolsPage);
        Command("window.maximize", L.T("command.window.maximize", "Maximize / Restore Window"), null, ToggleMaximize);
    }

    private void ToggleLineComment()
    {
        if (_active is { Kind: TabKind.File } && !_typingAssist.ToggleLineComment())
        {
            StatusText.Text = L.T("editor.noComments", "{0}: comments are not defined (no language plugin)", _active.LanguageName);
        }
    }

    private void ToggleBlockComment()
    {
        if (_active is { Kind: TabKind.File } && !_typingAssist.ToggleBlockComment())
        {
            StatusText.Text = L.T("editor.noComments", "{0}: comments are not defined (no language plugin)", _active.LanguageName);
        }
    }

    /// <summary>Tab strips have no visible scrollbar: the wheel (or a touchpad swipe) scrolls them sideways.</summary>
    private void OnTabStripWheel(object? sender, PointerWheelEventArgs e)
    {
        if (sender is not ScrollViewer scroll || scroll.Extent.Width <= scroll.Viewport.Width)
        {
            return;
        }

        var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
        var maxX = scroll.Extent.Width - scroll.Viewport.Width;
        scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X - delta * 60, 0, maxX), scroll.Offset.Y);
        e.Handled = true;
    }

    /// <summary>Scrolls a tab strip so the given tab is fully visible (after layout, when it has a container).</summary>
    private static void ScrollTabIntoView(ItemsControl strip, object? item)
    {
        if (item is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() => strip.ContainerFromItem(item)?.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void OnCodeCompletionItemTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CodeCompletionRow row)
        {
            _codeCompletion.Accept(row);
            Editor.Focus();
        }
    }

    // ---------- View state and status bar ----------

    /// <summary>Shows the welcome screen, the editor or the settings page depending on the active tab.</summary>
    private void UpdateView()
    {
        var kind = _active?.Kind;
        var hasEditor = _active?.HasEditor == true;
        WelcomePanel.IsVisible = _active is null;
        CodeGrid.IsVisible = hasEditor;
        SettingsHost.IsVisible = kind == TabKind.Settings;
        ViewHost.IsVisible = kind == TabKind.View;
        ViewHost.Content = kind == TabKind.View ? _active!.ViewContent : null;
        SettingsHost.Content = kind == TabKind.Settings ? _settingsView : null;
        if (!hasEditor && FindBar.IsVisible)
        {
            CloseFind();
        }

        ApplyPaneLayout();
        ShowTopBanner(); // some strips are only for one kind of file

        ShowFormat();
        if (_active is { Kind: TabKind.File })
        {
            LanguageText.Text = _active.LanguageName;
            UpdateCaretText();
        }
        else
        {
            LanguageText.Text = _active?.Kind == TabKind.Diff ? L.T("status.diffReadOnly", "Diff · read-only") : "";
            CaretText.Text = "";
        }

        // The project too: the taskbar and Alt+Tab show several windows by it.
        Title = string.Join(" — ", new[] { _active?.Title, _tree.RootPath is { } root ? FolderName(root) : null, "Atoll" }.OfType<string>());
        UpdateRunButton(); // whether F5 debugs or only runs depends on the file
    }

    private void UpdateCaretText()
    {
        if (_active?.Kind != TabKind.File)
        {
            return;
        }

        var caret = Editor.TextArea.Caret;
        CaretText.Text = L.T("status.caret", "Ln {0}, Col {1}", caret.Line, caret.Column);
    }

    private void SaveSession()
    {
        if (_restoringSession)
        {
            return;
        }

        // In strip order, the left half first.
        static List<string> FilesOf(IEnumerable<EditorTab> tabs) =>
            tabs.Where(t => t.Kind == TabKind.File && t.FilePath is not null).Select(t => t.FilePath!).ToList();
        _settings.OpenFiles = FilesOf(_groups.SelectMany(g => g.Tabs));
        _settings.ActiveFile = _groups[0].Active?.FilePath;
        var right = _groups.Count > 1 ? _groups[1] : null;
        _settings.SplitFiles = right is null ? new List<string>() : FilesOf(right.Tabs);
        _settings.SplitActiveFile = right?.Active?.FilePath;
        _settings.SplitFocused = right is not null && ReferenceEquals(right, _group);
        if (IsTerminalOpen && EditorColumn.RowDefinitions[2].ActualHeight > 0)
        {
            _settings.TerminalHeight = EditorColumn.RowDefinitions[2].ActualHeight;
        }

        SettingsStore.Save(_settings);
        if (_tree.RootPath is not null)
        {
            _sessions.Save(_settings);
        }
    }
}
