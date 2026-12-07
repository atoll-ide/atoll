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

    public MainWindow()
    {
        InitializeComponent();

        _settings = SettingsStore.Load();

        // An error in drawing or in an event handler must not close the IDE with unsaved files:
        // it is logged and the IDE goes on (AvaloniaEdit's next layout pass usually works).
        Dispatcher.UIThread.UnhandledException += OnUnhandledException;

        _editorService.Error += ex => StatusText.Text = $"Ошибка плагина: {ex.Message}";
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
        InitGroupCommands();
        InitTabDrag();
        WireEditorView(_group);

        // Tunnel: the wheel reaches us before the scroll presenter inside, which only scrolls sideways
        // for a horizontal swipe.
        TerminalTabScroll.AddHandler(PointerWheelChangedEvent, OnTabStripWheel, RoutingStrategies.Tunnel);


        Opened += async (_, _) =>
        {
            await RestoreSessionAsync();
            var startMs = Program.StartupClock.ElapsedMilliseconds;
            var restored = await RestoreBackupsAsync();
            ShowWelcomeIfFirstRun();
            StatusText.Text = restored > 0
                ? $"Восстановлены несохранённые правки после аварийного закрытия: {restored} файл(а/ов) — они не сохранены, сохраните нужное"
                : $"Готово · старт {startMs} мс" + (_pluginsStartMs > 0 ? $" (плагины {_pluginsStartMs} мс)" : "");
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
            StatusText.Text = $"Внутренняя ошибка ({e.Exception.GetType().Name}) записана в {_errorLog.FilePath}, работа продолжается";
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
        Command("file.openFolder", "Открыть папку…", "Ctrl+O", () => _ = PickFolderAsync());
        Command("file.openFile", "Открыть файл…", "Ctrl+Shift+O", () => _ = PickFileAsync());
        Command("file.save", "Сохранить", "Ctrl+S", () => _ = SaveActiveAsync());
        Command("file.saveAll", "Сохранить все", "Ctrl+Alt+S", () => _ = SaveAllAsync());
        Command("palette.files", "Перейти к файлу", "Ctrl+P", () => OpenPalette(""));
        Command("palette.commands", "Палитра команд", "Ctrl+Shift+P", () => OpenPalette(CommandPrefix), palette: false);
        Command("search.inFiles", "Найти в файлах", "Ctrl+Shift+F", OpenProjectSearch);
        Command("find.inFile", "Найти в файле", "Ctrl+F", () => OpenFileSearch(replace: false), editorOpen);
        Command("find.replace", "Заменить в файле", "Ctrl+H", () => OpenFileSearch(replace: true), editorOpen);
        Command("tabs.close", "Закрыть вкладку", "Ctrl+W", () =>
        {
            if (_active is not null) _ = CloseTabAsync(_active);
        });
        Command("tabs.closeAll", "Закрыть все вкладки", null, () => _ = CloseAllTabsAsync());
        Command("tabs.next", "Следующая вкладка", "Ctrl+Tab", () => SwitchTab(+1));
        Command("tabs.previous", "Предыдущая вкладка", "Ctrl+Shift+Tab", () => SwitchTab(-1));
        Command("editor.lineComment", "Закомментировать / раскомментировать строки", "Ctrl+/|Ctrl+Num/", ToggleLineComment);
        Command("editor.blockComment", "Закомментировать / раскомментировать блок", "Shift+Alt+A", ToggleBlockComment);
        Command("terminal.toggle", "Терминал: показать / скрыть", "Ctrl+`", ToggleTerminal);
        Command("terminal.new", "Терминал: новая вкладка", "Ctrl+Shift+`", () => NewTerminal(null));
        InitRun();
        InitTrust();
        Command("tree.refresh", "Обновить дерево файлов", null, RefreshTree);
        Command("tree.collapseAll", "Свернуть все папки", null, CollapseTree);
        Command("settings.open", "Настройки", "Ctrl+,", () => OpenSettings(_settingsView?.Current ?? AppearanceSection));
        Command("settings.appearance", "Внешний вид", null, () => OpenSettings(AppearanceSection));
        Command("settings.editor", "Настройки редактора", null, () => OpenSettings(EditorSection));
        Command("settings.keys", "Горячие клавиши", null, () => OpenSettings(KeysSection));
        Command("settings.plugins", "Плагины: включить или выключить", null, OpenPluginsPage);
        Command("plugins.bundles", "Плагины: наборы — чем занимаетесь?", null, OpenWelcome);
        Command("settings.tools", "Инструменты: компиляторы, SDK, программы", null, OpenToolsPage);
        Command("window.maximize", "Развернуть / восстановить окно", null, ToggleMaximize);
    }

    private void ToggleLineComment()
    {
        if (_active is { Kind: TabKind.File } && !_typingAssist.ToggleLineComment())
        {
            StatusText.Text = $"{_active.LanguageName}: комментарии не описаны (нет плагина языка)";
        }
    }

    private void ToggleBlockComment()
    {
        if (_active is { Kind: TabKind.File } && !_typingAssist.ToggleBlockComment())
        {
            StatusText.Text = $"{_active.LanguageName}: комментарии не описаны (нет плагина языка)";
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

        if (_active is { Kind: TabKind.File, Format: { } format })
        {
            EncodingText.Text = format.EncodingLabel;
            LineEndingText.Text = format.LineEndingLabel;
            IndentText.Text = _active.Indent.Label;
            LanguageText.Text = _active.LanguageName;
            UpdateCaretText();
        }
        else
        {
            EncodingText.Text = "";
            LineEndingText.Text = "";
            IndentText.Text = "";
            LanguageText.Text = _active?.Kind == TabKind.Diff ? "Diff · только чтение" : "";
            CaretText.Text = "";
        }

        Title = _active is null ? "Atoll" : $"{_active.Title} — Atoll";
    }

    private void UpdateCaretText()
    {
        if (_active?.Kind != TabKind.File)
        {
            return;
        }

        var caret = Editor.TextArea.Caret;
        CaretText.Text = $"Стр {caret.Line}, стлб {caret.Column}";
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
    }
}
