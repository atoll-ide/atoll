using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using Atoll.App.Editor;
using Atoll.App.UI;
using Atoll.Sdk.UI;
using Atoll.App.Workspace;
using Atoll.Core.Editing;
using Atoll.Core.Files;
using Atoll.Core.Settings;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>Folder tree, tabs, opening, saving and closing files.</summary>
public partial class MainWindow
{
    /// <summary>Files above this size open without syntax highlighting.</summary>
    private const long LargeFileThreshold = 10L * 1024 * 1024;

    private bool _forceClose;

    // ---------- Session ----------

    private async Task RestoreSessionAsync()
    {
        if (_settings.LastFolder is { } folder && Directory.Exists(folder))
        {
            OpenFolder(folder);
        }

        // Each opened file saves the session, which would overwrite the active file (no tab is active yet)
        // and shorten the list of files: nothing is saved until the whole session is back.
        var (leftFiles, splitFiles) = SplitLayout.Read(_settings.OpenFiles, _settings.SplitFiles);
        var files = leftFiles.Concat(splitFiles).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var activeFile = _settings.ActiveFile;
        var splitActiveFile = _settings.SplitActiveFile;
        var splitFocused = _settings.SplitFocused;
        _restoringSession = true;
        try
        {
            foreach (var path in files)
            {
                await OpenFileAsync(path, activate: false);
            }

            if (_groups.Count == 1)
            {
                RestoreSplit(activeFile, leftFiles, splitFiles, splitActiveFile, splitFocused);
            }
        }
        finally
        {
            _restoringSession = false;
        }

        SaveSession();
    }

    /// <summary>
    /// The halves as they were: the right one's files move there (or get a twin there if they are on the left
    /// too), each half shows its file, the focus where it was.
    /// </summary>
    private void RestoreSplit(string? activeFile, System.Collections.Generic.List<string> leftFiles,
        System.Collections.Generic.List<string> splitFiles, string? splitActiveFile, bool splitFocused)
    {
        // Every file is open once, in the first half, at this point.
        var left = _groups[0];
        var splitTabs = splitFiles.Select(FileTab).OfType<EditorTab>().Distinct().ToList();
        EditorGroup? right = null;
        if (splitTabs.Count > 0)
        {
            var onLeft = new System.Collections.Generic.HashSet<string>(leftFiles, StringComparer.OrdinalIgnoreCase);
            right = EnsureSecondGroup();
            foreach (var tab in splitTabs)
            {
                if (onLeft.Contains(tab.FilePath!))
                {
                    AddTab(tab.CreateTwin(), right);
                }
                else
                {
                    MoveTabToGroup(tab, right, activate: false, removeEmptySource: false);
                }
            }

            if (left.Tabs.Count == 0)
            {
                RemoveGroupIfEmpty(left); // the left half's files are gone from the disk: no split
                right = null;
            }
            else
            {
                var shownRight = right.Tabs.FirstOrDefault(t => string.Equals(t.FilePath, splitActiveFile, StringComparison.OrdinalIgnoreCase));
                Activate(shownRight ?? right.Tabs[^1]);
            }
        }

        var first = _groups[0];
        var active = first.Tabs.FirstOrDefault(t => string.Equals(t.FilePath, activeFile, StringComparison.OrdinalIgnoreCase))
                     ?? first.Tabs.LastOrDefault();
        if (active is not null)
        {
            Activate(active);
        }

        if (right is not null && splitFocused && right.Active is { } focused)
        {
            Activate(focused);
        }
    }

    /// <summary>True while <see cref="RestoreSessionAsync"/> opens the files of the last session.</summary>
    private bool _restoringSession;

    // ---------- Folder and tree ----------

    private void OnOpenFolderClick(object? sender, RoutedEventArgs e) => _ = PickFolderAsync();

    private void OnOpenFileClick(object? sender, RoutedEventArgs e) => _ = PickFileAsync();

    private async Task PickFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = L.T("files.pickFolder.title", "Open Folder"),
            AllowMultiple = false
        });

        var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (path is not null)
        {
            await OpenProjectAsync(path);
        }
    }

    private async Task PickFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("files.pickFile.title", "Open File"),
            AllowMultiple = true
        });

        foreach (var file in files)
        {
            if (file.TryGetLocalPath() is { } path)
            {
                await OpenFileAsync(path, activate: true);
            }
        }
    }

    private void OpenFolder(string path)
    {
        if (!string.Equals(_tree.RootPath, path, StringComparison.OrdinalIgnoreCase))
        {
            SelectRunTarget(null); // the configuration chosen was of the other project
        }

        _tree.Open(path);
        WatchFolder(path);
        _settings.LastFolder = path;
        WindowLink.Windows.Update(w => w with { Folder = path });

        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(name))
        {
            name = path;
        }

        TreeHeader.Text = name.ToUpperInvariant();
        ProjectName.Text = name;
        ToolTip.SetTip(ProjectButton, path);
        _settings.RememberFolder(path);
        WorkspaceText.Text = L.T("files.searchBox", "{0} — search files and commands", name);
        TreePlaceholder.IsVisible = false;
        TreeNewButton.IsVisible = true;

        _fileIndex = new();
        _ = RebuildFileIndexAsync();
        OnFolderOpenedForTrust();
        RootFolderChanged?.Invoke();
        UpdateView(); // the window's title has the project
    }

    /// <summary>Re-reads the folder from disk; expanded folders stay expanded.</summary>
    private void RefreshTree()
    {
        if (_tree.RootPath is not null)
        {
            _tree.Refresh();
            _ = RebuildFileIndexAsync();
        }
    }

    /// <summary>Re-reads the folder from disk; all folders end up collapsed.</summary>
    private void CollapseTree()
    {
        if (_tree.RootPath is { } root)
        {
            _tree.Open(root);
            _ = RebuildFileIndexAsync();
        }
    }

    private FolderWatcher? _folderWatcher;

    /// <summary>
    /// Files created, deleted or renamed outside the IDE show up in the tree and in "go to file" by
    /// themselves. If the folder cannot be watched (some network drives), returning to the window re-reads it.
    /// </summary>
    private void WatchFolder(string path)
    {
        _folderWatcher?.Dispose();
        _folderWatcher = null;
        try
        {
            var watcher = new FolderWatcher(path);
            watcher.Changed += () => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_folderWatcher, watcher))
                {
                    RefreshTree();
                    RefreshDeletedFiles();
                    _ = RefreshEditorConfigAsync(); // one may have appeared or gone
                    FilesChangedOnDisk?.Invoke();
                }
            });
            watcher.ContentChanged += () => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_folderWatcher, watcher))
                {
                    _ = CheckOpenFilesOnDiskAsync();
                    _ = RefreshEditorConfigAsync();
                }
            });
            _folderWatcher = watcher;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Not watchable: OnWindowActivatedRefreshTree still catches up when the user comes back.
        }
    }

    private void OnWindowActivatedRefreshTree()
    {
        _ = CheckOpenFilesOnDiskAsync(); // files outside the folder, or a folder that cannot be watched
        _ = RefreshEditorConfigAsync();

        if (_tree.RootPath is not null)
        {
            _tree.Refresh(); // cheap: only the root and the expanded folders are read
            if (_folderWatcher is null)
            {
                _ = RebuildFileIndexAsync();
            }
        }
    }

    private void OnTreeRowTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is FileTreeRow row)
        {
            ActivateTreeRow(row);
        }
    }

    private void OnFileListKeyDown(object? sender, KeyEventArgs e)
    {
        if (FileList.SelectedItem is not FileTreeRow row)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                ActivateTreeRow(row);
                e.Handled = true;
                break;
            case Key.Right when row is { IsDirectory: true, IsExpanded: false }:
                _tree.Expand(row);
                e.Handled = true;
                break;
            case Key.Right when row.IsDirectory:
                GoToTreeRow(_tree.FirstChild(row));
                e.Handled = true;
                break;
            case Key.Left when row is { IsDirectory: true, IsExpanded: true }:
                _tree.Collapse(row);
                e.Handled = true;
                break;
            case Key.Left:
                GoToTreeRow(_tree.Parent(row));
                e.Handled = true;
                break;
        }
    }

    private void GoToTreeRow(FileTreeRow? row)
    {
        if (row is not null)
        {
            FileList.SelectedItem = row;
            FileList.ScrollIntoView(row);
            FileList.ContainerFromItem(row)?.Focus(NavigationMethod.Directional);
        }
    }

    private void ActivateTreeRow(FileTreeRow row)
    {
        if (row.IsDirectory)
        {
            _tree.Toggle(row);
        }
        else
        {
            _ = OpenFileAsync(row.FullPath, activate: true);
        }
    }

    // ---------- Tabs ----------

    /// <param name="again">A second tab even if the file has one: its name changed, only in the case of letters.</param>
    private async Task OpenFileAsync(string path, bool activate, bool again = false)
    {
        var existing = FileTab(path);
        if (existing is not null && !again)
        {
            if (activate) Activate(existing);
            return;
        }

        if (Atoll.App.UI.ImageView.IsImage(path))
        {
            // A picture: a view tab, not its bytes as text.
            ((Atoll.Sdk.IIdeHost)this).OpenView("image:" + path, Path.GetFileName(path), new Atoll.App.UI.ImageView(path));
            return;
        }

        try
        {
            var info = new FileInfo(path);
            var sw = Stopwatch.StartNew();
            var fallbackIndent = DefaultIndent;
            var useEditorConfig = EditorPrefs.EditorConfig;
            var stamp = FileStamp.Of(path); // before reading: a write during the read is seen as a change later
            var (content, indent, rules) = await Task.Run(() =>
            {
                var bytes = File.ReadAllBytes(path);
                RecordOpened(path, bytes, stamp);
                var read = TextFile.Decode(bytes);
                var found = RulesFor(path, useEditorConfig);
                if (bytes.Length == 0)
                {
                    read = read with { Format = found.FormatOfEmpty(read.Format) };
                }

                return (read, IndentStyle.Detect(read.Text, fallbackIndent), found);
            });

            // TextDocument belongs to the thread that created it, so create it on the UI thread.
            var document = new TextDocument(content.Text);
            var (scope, language) = _highlighter.Detect(path);
            if (info.Length > LargeFileThreshold)
            {
                scope = null; // very large files open without highlighting
            }

            var tab = EditorTab.ForFile(path, document, content.Format, scope, language, indent, fallbackIndent, rules, info.Length > LargeFileThreshold);
            // On every tab of the file (it may be open in both halves).
            document.TextChanged += (_, _) => SetDirty(document, !document.UndoStack.IsOriginalFile);
            // Grouped edits (RunUpdate: rename, formatting, auto-closed pairs) raise TextChanged before the
            // undo stack records them, so IsOriginalFile is still true there: follow the stack itself too.
            document.UndoStack.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(UndoStack.IsOriginalFile))
                {
                    SetDirty(document, !document.UndoStack.IsOriginalFile);
                }
            };
            document.Changing += (_, e) => ShiftBreakpoints(path, document, e);
            tab.EditorDocument = new EditorDocument(path, _languages.LanguageIdFor(path), document, () => CaretOf(document), () => SelectionOf(document));

            // Before plugins hear of the file: what they report on opening (a file too large for the
            // language server) must not be replaced by this line.
            StatusText.Text = info.Length > LargeFileThreshold
                ? L.T("files.opened.large", "{0}: large file, highlighting is off · {1} ms", tab.Title, sw.ElapsedMilliseconds)
                : L.T("files.opened", "{0} opened · {1} ms", tab.Title, sw.ElapsedMilliseconds);

            AddTab(tab);
            RememberDiskStamp(path, stamp);
            _editorService.NotifyOpened(tab.EditorDocument);
            if (activate)
            {
                Activate(tab);
            }

            SuggestPluginFor(path);
            _closedTabs.Forget(path);
            SaveSession();
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("files.openFailed", "Could not open {0}: {1}", Path.GetFileName(path), ex.Message);
        }
    }

    private void Activate(EditorTab tab)
    {
        if (tab.Group is { } group && !ReferenceEquals(group, _group))
        {
            FocusGroup(group);
        }

        if (_active is { HasEditor: true })
        {
            _active.CaretOffset = Editor.CaretOffset;
            // Not while its own position is still being restored: the tab is activated twice in a row
            // (Ctrl+P), and the second time the view was still at 0, which replaced the remembered place.
            if (!ReferenceEquals(_restoringScroll, _active))
            {
                _active.ScrollOffset = (Editor.HorizontalOffset, Editor.VerticalOffset);
            }
        }

        foreach (var t in _group.Tabs)
        {
            t.IsActive = ReferenceEquals(t, tab);
        }

        _active = tab;
        ScrollTabIntoView(TabStrip, tab);
        _codeCompletion.Reset();
        HideCodePopups();
        _editorService.SetActive(tab.EditorDocument);
        _diagnosticsView.Show(tab.EditorDocument);

        if (tab.HasEditor && tab.Document is not null)
        {
            // Before the document changes: both hold positions of the old document (see UninstallFolding).
            UninstallFolding();
            ClearSymbolHighlights();
            HideBulb();
            Editor.Document = tab.Document;
            ((IdeTextEditor)Editor).FileTitle = tab.Title;
            Editor.IsReadOnly = tab.Kind == TabKind.Diff;
            ApplyIndent(Editor, tab);
            _highlighter.Apply(tab.GrammarScope);
            Editor.CaretOffset = Math.Clamp(tab.CaretOffset, 0, tab.Document.TextLength);
            RestoreScroll(tab);
            RefreshGutterLayout();

            if (FindBar.IsVisible)
            {
                RecomputeMatches(moveToNearest: false);
            }
        }

        UpdateView();
        if (tab.HasEditor && tab.Document is not null)
        {
            FocusCode(); // after UpdateView: the first file shows the editor, and a hidden one takes no focus
        }

        OnLanguageTabActivated(tab);
    }

    /// <summary>
    /// Scrolls the caret into view once the editor has a size. Before the first layout (restoring
    /// the session) the text view is 0×0, and AvaloniaEdit would scroll by a line to "fit" the caret
    /// into nothing: the file then opened with its first line hidden.
    /// </summary>
    private void BringCaretToView()
    {
        if (Editor.TextArea.TextView.Bounds.Height > 0)
        {
            Editor.TextArea.Caret.BringCaretToView();
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (Editor.TextArea.TextView.Bounds.Height > 0)
            {
                Editor.TextArea.Caret.BringCaretToView();
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// After a document change AvaloniaEdit kept the gutter laid out for the old one: the line numbers
    /// of a 480 000-line file stayed two digits wide and ran off the left edge (a window resize fixed it).
    /// Measures the margins and everything up to the editor again once the change is laid out.
    /// </summary>
    private void RefreshGutterLayout()
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var margin in Editor.TextArea.LeftMargins)
            {
                for (Avalonia.Visual? v = margin; v is not null && !ReferenceEquals(v, Editor); v = v.GetVisualParent())
                {
                    (v as Avalonia.Layout.Layoutable)?.InvalidateMeasure();
                }
            }

            Editor.InvalidateMeasure();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// After the new document is laid out: the tab's own scroll position (as it was left), or the caret
    /// for a tab shown the first time. Right after a document change AvaloniaEdit has no lines for it yet,
    /// and scrolling to the caret at once moved the view by a line (the first line was hidden).
    /// If the caret was moved meanwhile (a jump to a definition), that place stays.
    /// </summary>
    private void RestoreScroll(EditorTab tab)
    {
        // This half's editor, also if another half gets the focus before the layout is done.
        var group = _group;
        var editorControl = Editor;
        var caret = Editor.CaretOffset;
        var document = tab.Document;
        var textView = Editor.TextArea.TextView;
        var tries = 0;
        var done = false;
        EventHandler? onLayout = null;

        _restoringScroll = tab;

        void Finish()
        {
            done = true;
            textView.LayoutUpdated -= onLayout;
            if (ReferenceEquals(group.RestoringScroll, tab))
            {
                group.RestoringScroll = null;
            }
        }

        // Tried after each layout until it holds: right after the document change the scroll viewer
        // still has the old (or no) extent and clamps the offset to 0 — the file jumped to its start.
        void Attempt()
        {
            if (done)
            {
                return;
            }

            if (!ReferenceEquals(group.Active, tab) || !ReferenceEquals(editorControl.Document, document) || editorControl.CaretOffset != caret)
            {
                Finish(); // another tab, or someone moved the caret and scrolled to it (a jump to a definition)
                return;
            }

            if (textView.Bounds.Height <= 0)
            {
                return; // not laid out yet: wait for the next layout
            }

            if (tab.ScrollOffset is not { } offset)
            {
                editorControl.TextArea.Caret.BringCaretToView();
                Finish();
                return;
            }

            // Not ScrollToVerticalOffset/ScrollToHorizontalOffset: in AvaloniaEdit 12 they only apply the template.
            if (editorControl.FindDescendantOfType<ScrollViewer>() is { } scrollViewer)
            {
                scrollViewer.Offset = new Avalonia.Vector(offset.Horizontal, offset.Vertical);
            }
            var reached = Math.Abs(editorControl.VerticalOffset - offset.Vertical) < 1;
            var cannotReach = editorControl.ExtentHeight > 0 && editorControl.ExtentHeight - editorControl.ViewportHeight < offset.Vertical - 1
                && tries > 3; // the file got shorter meanwhile: as far as it goes
            if (reached || cannotReach || ++tries > 20)
            {
                Finish();
            }
        }

        onLayout = (_, _) => Dispatcher.UIThread.Post(Attempt, DispatcherPriority.Background);
        textView.LayoutUpdated += onLayout;
        Dispatcher.UIThread.Post(Attempt, DispatcherPriority.Background);
    }


    private void SwitchTab(int direction)
    {
        var tabs = _group.Tabs;
        if (tabs.Count < 2 || _active is null)
        {
            return;
        }

        var index = (tabs.IndexOf(_active) + direction + tabs.Count) % tabs.Count;
        Activate(tabs[index]);
    }

    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not EditorTab tab)
        {
            return;
        }

        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsMiddleButtonPressed)
        {
            _ = CloseTabAsync(tab);
        }
        else if (point.Properties.IsLeftButtonPressed)
        {
            Activate(tab);
            BeginTabPress(tab, e); // a press that moves becomes a drag
        }
        else if (point.Properties.IsRightButtonPressed && sender is Control anchor)
        {
            ShowTabMenu(tab, anchor);
        }

        e.Handled = true;
    }

    private void OnTabCloseClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is EditorTab tab)
        {
            _ = CloseTabAsync(tab);
        }
    }

    private async Task CloseTabAsync(EditorTab tab)
    {
        // Open in the other half too: nothing is lost, the question comes with its last tab.
        if (tab is { IsDirty: true, Twin: null })
        {
            var answer = await new ConfirmDialog(
                L.T("files.saveChanges.title", "Save changes?"),
                L.T("files.saveChanges.text", "“{0}” has changed. Save it before closing?", tab.Title)).ShowDialog<ConfirmResult>(this);

            if (answer == ConfirmResult.Cancel)
            {
                return;
            }

            if (answer == ConfirmResult.Save && !await SaveAsync(tab))
            {
                return;
            }

            if (answer == ConfirmResult.Discard)
            {
                RecordUnsaved(tab);
            }
        }

        RemoveTab(tab);
    }

    /// <summary>
    /// Takes a tab away without asking. The file stays open while its twin (the other half's tab) stays: the
    /// twin gets the pane, plugins hear of closing only with the last tab.
    /// </summary>
    private void RemoveTab(EditorTab tab)
    {
        var twin = tab.Twin;
        if (twin is null)
        {
            RememberClosedTab(tab);
        }

        var group = tab.Group ?? _group;
        if (ReferenceEquals(group.Active, tab))
        {
            group.View.Completion.Reset();
            HideCodePopups();
        }

        DetachTab(tab); // its half shows the neighbour, or nothing
        _tabs.Remove(tab);
        tab.Group = null;
        tab.Unlink();
        if (twin is null && tab.EditorDocument is { } closedDocument)
        {
            _editorService.NotifyClosed(closedDocument);
        }

        if (twin is null && tab is { Kind: TabKind.File, FilePath: { } closedPath })
        {
            DeleteBackup(closedPath); // saved, or the user chose to throw the edits away
            ForgetDiskStamp(closedPath);
        }

        if (twin is not null && tab.Pane is { } pane)
        {
            tab.Pane = null;
            twin.Pane = pane;
            if (twin.Group is { } twinGroup && ReferenceEquals(twinGroup.Active, twin))
            {
                InGroup(twinGroup, UpdateView);
            }
        }

        if (group.Active is null)
        {
            InGroup(group, () => OnLanguageTabActivated(null));
        }

        RemoveGroupIfEmpty(group);
        SaveSession();
    }

    // ---------- Saving ----------

    private async Task SaveActiveAsync()
    {
        if (_active is { Kind: TabKind.File })
        {
            await SaveAsync(_active);
        }
    }

    private async Task SaveAllAsync()
    {
        var dirty = OnePerFile(_tabs.Where(t => t.IsDirty)).ToList();
        foreach (var tab in dirty)
        {
            if (!await SaveAsync(tab))
            {
                return;
            }
        }

        if (dirty.Count > 0)
        {
            StatusText.Text = L.T("files.savedMany", "Files saved: {0}", dirty.Count);
        }
    }

    private async Task CloseAllTabsAsync()
    {
        foreach (var tab in _tabs.ToList())
        {
            await CloseTabAsync(tab);
            if (_tabs.Contains(tab))
            {
                return; // The user pressed "Cancel" in the save dialog.
            }
        }
    }

    /// <summary>Saves a file tab in its original encoding and line endings. Returns false on error.</summary>
    /// <param name="formatFirst">false for auto-save: formatting would move the text under the cursor while typing.</param>
    /// <param name="kind">What the history of the file says about this version.</param>
    private async Task<bool> SaveAsync(EditorTab tab, bool formatFirst = true, VersionKind kind = VersionKind.Saved)
    {
        if (tab.Kind != TabKind.File || tab.Document is null || tab.Format is null || tab.FilePath is null)
        {
            return true;
        }

        if (formatFirst)
        {
            await FormatBeforeSaveAsync(tab);
        }

        await ApplyRulesBeforeSaveAsync(tab, whole: formatFirst);

        var text = tab.Document.Text;
        var path = tab.FilePath;
        var format = tab.Format;

        try
        {
            var known = _diskStamps.TryGetValue(path, out var stamp) ? stamp : (FileStamp?)null;
            await Task.Run(() =>
            {
                RecordBeforeOverwriting(path, known);
                TextFile.Save(path, text, format);
                format = format with { LineEnding = TextFile.DetectLineEnding(text) };
            });
            _history.Add(path, kind, () => TextFile.Encode(text, format));
            RememberDiskStamp(path);
            CloseBanner(DiskBannerId(path), -1);
            foreach (var same in SameFile(tab))
            {
                same.Format = format;
                ForgetConversion(same, written: true);
            }

            tab.Document.UndoStack.MarkAsOriginalFile();
            SetDirty(tab.Document, false);
            ShowFormat();
            if (EditorConfig.IsConfig(path))
            {
                _ = RefreshEditorConfigAsync();
            }

            StatusText.Text = L.T("files.saved", "Saved: {0}", tab.Title);
            FileSaved?.Invoke(path);
            return true;
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("files.saveFailed", "Could not save {0}: {1}", tab.Title, ex.Message);
            return false;
        }
    }

    // ---------- Closing the window ----------

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        _shutdown |= e.CloseReason == WindowCloseReason.OSShutdown;
        if (!_forceClose && _closingAll)
        {
            e.Cancel = true; // already closing, together with the other windows
            return;
        }

        if (!_forceClose && _tabs.Any(t => t.IsDirty))
        {
            e.Cancel = true;
            _ = ConfirmCloseWindowAsync();
            return;
        }

        SavePlacement();
        SaveSession();
        base.OnClosing(e);
    }

    /// <summary>Closes all windows as usual (unsaved files are asked about, the sessions are saved) and opens them again.</summary>
    private void RestartIde() => _ = CloseAllWindowsAsync(() => Program.RestartRequested = true);

    private static string UnsavedOnExit => L.T("files.unsavedOnExit.text", "Changed: {0}. Save them before exiting?");

    private async Task ConfirmCloseWindowAsync()
    {
        if (await ConfirmUnsavedAsync(UnsavedOnExit))
        {
            _forceClose = true;
            Close();
        }
        else
        {
            _shutdown = false;
        }
    }

    /// <summary>Asks once about all unsaved files. False: the user went back, or a file could not be saved.</summary>
    /// <param name="question">With {0} for the names of the files.</param>
    private async Task<bool> ConfirmUnsavedAsync(string question)
    {
        var dirty = OnePerFile(_tabs.Where(t => t.IsDirty)).ToList();
        if (dirty.Count == 0)
        {
            return true;
        }

        var names = string.Join(", ", dirty.Take(5).Select(t => t.Title)) + (dirty.Count > 5 ? "…" : "");

        var answer = await new ConfirmDialog(
            L.T("files.unsavedOnExit.title", "There are unsaved files"),
            string.Format(question, names),
            saveText: L.T("files.saveAll", "Save All")).ShowDialog<ConfirmResult>(this);

        if (answer == ConfirmResult.Cancel)
        {
            return false;
        }

        if (answer == ConfirmResult.Save)
        {
            foreach (var tab in dirty)
            {
                if (!await SaveAsync(tab))
                {
                    return false; // Keep the window open if something could not be saved.
                }
            }
        }
        else
        {
            dirty.ForEach(RecordUnsaved);
        }

        return true;
    }
}
