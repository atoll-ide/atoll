using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Atoll.App.Editor;
using Atoll.App.Workspace;
using Atoll.Core.Editing;
using Atoll.Core.Files;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App;

/// <summary>
/// New files and folders, renaming, deleting (into the Recycle Bin) and "Save As". An open file that gets another
/// path keeps its tab, unsaved edits, caret and breakpoints.
/// </summary>
public partial class MainWindow
{
    private const string ImageTabPrefix = "image:";

    private void InitFileOperations()
    {
        Command("file.new", L.T("command.file.new", "New File…"), "Ctrl+N", () => _ = NewFileAsync(NewItemFolder()));
        Command("file.newFolder", L.T("command.file.newFolder", "New Folder…"), null, () => _ = BackToTreeAsync(() => NewFolderAsync(NewItemFolder())));
        Command("file.saveAs", L.T("command.file.saveAs", "Save As…"), "Ctrl+Shift+S", () => _ = SaveAsAsync(), () => _active is { Kind: TabKind.File });
        // Only for the row under the keyboard: from the palette it would not be clear which file goes.
        Command("tree.rename", L.T("command.tree.rename", "Rename the File or Folder"), "F2", () => _ = BackToTreeAsync(() => RenameAsync(SelectedRow!.FullPath)), IsRowFocused, palette: false);
        Command("tree.delete", L.T("command.tree.delete", "Delete the File or Folder"), "Delete", () => _ = BackToTreeAsync(() => DeleteAsync(SelectedRow!.FullPath)), IsRowFocused, palette: false);
        Command("tree.cut", L.T("command.tree.cut", "Cut the File or Folder"), "Ctrl+X", () => _ = ToClipboardAsync(SelectedRow!.FullPath, cut: true), IsRowFocused, palette: false);
        Command("tree.copy", L.T("command.tree.copy", "Copy the File or Folder"), "Ctrl+C", () => _ = ToClipboardAsync(SelectedRow!.FullPath, cut: false), IsRowFocused, palette: false);
        Command("tree.paste", L.T("command.tree.paste", "Paste Files into the Folder"), "Ctrl+V", () => _ = BackToTreeAsync(() => PasteAsync(NewItemFolder()!)), () => _tree.RootPath is not null && IsTreeFocused(), palette: false);

        FileList.ContextRequested += OnTreeContextRequested;
        TreeNewButton.Click += (_, _) => ShowTreeMenu(null, TreeNewButton, onlyNew: true);
    }

    private FileTreeRow? SelectedRow => FileList.SelectedItem as FileTreeRow;

    private bool IsTreeFocused() =>
        FocusManager?.GetFocusedElement() is Visual focused && (focused == FileList || FileList.IsVisualAncestorOf(focused));

    /// <summary>
    /// What was started from the tree with the keyboard ends in the tree: its rows are new after the change, and an
    /// open file that moved has taken the focus. After a deletion — the row that is now in its place.
    /// </summary>
    private async Task BackToTreeAsync(Func<Task> action)
    {
        var fromTree = IsTreeFocused();
        var index = FileList.SelectedIndex;
        await action();
        if (fromTree)
        {
            Dispatcher.UIThread.Post(() => FocusTree(index), DispatcherPriority.Loaded);
        }
    }

    private bool FocusTree(int otherwise)
    {
        if (FileList is not { IsEffectivelyVisible: true, ItemCount: > 0 })
        {
            return false;
        }

        if (FileList.SelectedIndex < 0)
        {
            FileList.SelectedIndex = Math.Clamp(otherwise, 0, FileList.ItemCount - 1);
        }

        return (FileList.ContainerFromIndex(FileList.SelectedIndex) ?? FileList).Focus(NavigationMethod.Tab);
    }

    private bool IsRowFocused() => SelectedRow is not null && IsTreeFocused();

    /// <summary>Where something new goes: next to the selected row (into it, if it is a folder), else into the project.</summary>
    private string? NewItemFolder() => SelectedRow is { } row ? FolderOf(row) : _tree.RootPath;

    private static string FolderOf(FileTreeRow row) => row.IsDirectory ? row.FullPath : Path.GetDirectoryName(row.FullPath)!;

    // ---------- The menu of the file tree ----------

    private void OnTreeContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_tree.RootPath is null)
        {
            return;
        }

        e.Handled = true;
        var byMouse = e.TryGetPosition(FileList, out _);
        var row = (e.Source as Control)?.DataContext as FileTreeRow ?? (byMouse ? null : SelectedRow);
        FileList.SelectedItem = row;
        ShowTreeMenu(row, byMouse ? null : row is null ? FileList : FileList.ContainerFromItem(row));
    }

    /// <param name="row">null: the empty place under the files, that is the project folder.</param>
    /// <param name="anchor">The menu opens under it; null: at the pointer.</param>
    private void ShowTreeMenu(FileTreeRow? row, Control? anchor, bool onlyNew = false)
    {
        if (_tree.RootPath is not { } root)
        {
            return;
        }

        var menu = new ContextMenu();
        void Item(string header, Action action, string? command = null)
        {
            var item = new MenuItem { Header = header, InputGesture = command is null ? null : MenuGesture(ShortcutOf(command)) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        var folder = onlyNew ? NewItemFolder() : row is null ? root : FolderOf(row);
        if (row is { IsDirectory: false })
        {
            Item(L.T("tree.open", "Open"), () => _ = OpenFileAsync(row.FullPath, activate: true));
            Item(L.T("tree.openWith", "Open With…"), () => _ = OpenWithAsync(row.FullPath));
            Item(L.T("command.file.history", "File History"), () => ShowHistory(row.FullPath));
            menu.Items.Add(new Separator());
        }

        Item(L.T("command.file.new", "New File…"), () => _ = NewFileAsync(folder), "file.new");
        Item(L.T("command.file.newFolder", "New Folder…"), () => _ = NewFolderAsync(folder), "file.newFolder");
        if (!onlyNew)
        {
            menu.Items.Add(new Separator());
            if (row is not null)
            {
                Item(L.T("editorMenu.cut", "Cut"), () => _ = ToClipboardAsync(row.FullPath, cut: true), "tree.cut");
                Item(L.T("editorMenu.copy", "Copy"), () => _ = ToClipboardAsync(row.FullPath, cut: false), "tree.copy");
            }

            Item(L.T("editorMenu.paste", "Paste"), () => _ = PasteAsync(folder!), "tree.paste");
            menu.Items.Add(new Separator());
            if (row is not null)
            {
                Item(L.T("tree.rename", "Rename…"), () => _ = RenameAsync(row.FullPath), "tree.rename");
                Item(L.T("tree.delete", "Delete"), () => _ = DeleteAsync(row.FullPath), "tree.delete");
                menu.Items.Add(new Separator());
                Item(L.T("tabs.copyPath", "Copy Path"), () => _ = CopyTextAsync(row.FullPath));
                Item(L.T("tabs.copyRelativePath", "Copy Relative Path"), () => _ = CopyTextAsync(Path.GetRelativePath(root, row.FullPath).Replace('\\', '/')));
            }

            Item(L.T("tree.showInExplorer", "Show in File Explorer"), () => ShowInExplorer(row?.FullPath ?? root));
            menu.Items.Add(new Separator());
            Item(L.T("command.file.deleted", "Deleted Files"), ShowDeletedFiles);
        }

        if (anchor is not null)
        {
            menu.PlacementTarget = anchor;
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        }

        menu.Open(FileList);
    }

    private void ShowInExplorer(string path)
    {
        // By its full path, not by name (docs/SECURITY.md, S9).
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        try
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(explorer, $"/select,\"{path}\"") { UseShellExecute = false });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            StatusText.Text = e.Message;
        }
    }

    private async Task OpenWithAsync(string path)
    {
        try
        {
            await OnShellThreadAsync(owner =>
            {
                FileOperations.OpenWith(path, owner);
                return true;
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = L.T("files.openFailed", "Could not open {0}: {1}", Path.GetFileName(path), e.Message);
        }
    }

    // ---------- Move and copy ----------

    /// <summary>What Ctrl+X took. The files themselves are in the clipboard of the system, so they can be pasted in Explorer too (as a copy).</summary>
    private string? _cutPath;

    private async Task ToClipboardAsync(string path, bool cut)
    {
        IStorageItem? item = Directory.Exists(path)
            ? await StorageProvider.TryGetFolderFromPathAsync(path)
            : await StorageProvider.TryGetFileFromPathAsync(path);
        if (item is null || Clipboard is not { } clipboard)
        {
            return;
        }

        await clipboard.SetFileAsync(item);
        _cutPath = cut ? path : null;
        StatusText.Text = cut
            ? L.T("fileops.cut", "{0}: choose a folder and paste (Ctrl+V) to move it there", Path.GetFileName(path))
            : L.T("fileops.copied", "{0}: choose a folder and paste (Ctrl+V)", Path.GetFileName(path));
    }

    private async Task PasteAsync(string folder)
    {
        var paths = Clipboard is { } clipboard
            ? (await clipboard.TryGetFilesAsync() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().Select(p => p.TrimEnd(Path.DirectorySeparatorChar)).ToList()
            : [];
        if (paths.Count == 0)
        {
            StatusText.Text = L.T("fileops.nothingToPaste", "There are no files in the clipboard");
            return;
        }

        // Something else may have been copied since the cut.
        if (_cutPath is { } cut && paths.Count == 1 && string.Equals(paths[0], cut, StringComparison.OrdinalIgnoreCase))
        {
            if (await MoveIntoAsync(cut, folder))
            {
                _cutPath = null;
                await Clipboard!.ClearAsync();
            }

            return;
        }

        foreach (var path in paths)
        {
            if (!await CopyIntoAsync(path, folder))
            {
                return; // it has said why
            }
        }
    }

    private async Task DropInTreeAsync(string path, string folder, bool copy)
    {
        if (copy)
        {
            await CopyIntoAsync(path, folder);
            return;
        }

        // A hand that slips would move a file without a word.
        if (await new ConfirmDialog(L.T("fileops.move.title", "Move?"),
                    L.T("fileops.move.text", "Move “{0}” to “{1}”?", Path.GetFileName(path), Path.GetFileName(folder)),
                    saveText: L.T("fileops.move.ok", "Move"), discardText: null).ShowDialog<ConfirmResult>(this) == ConfirmResult.Save)
        {
            await MoveIntoAsync(path, folder);
        }
    }

    private async Task<bool> MoveIntoAsync(string path, string folder)
    {
        var name = Path.GetFileName(path);
        var target = Path.Combine(folder, name);
        if (string.Equals(path, target, StringComparison.OrdinalIgnoreCase))
        {
            return true; // it is there
        }

        if (!FileOperations.FitsInto(path, folder))
        {
            StatusText.Text = L.T("fileops.intoItself", "{0}: a folder cannot go into itself", name);
            return false;
        }

        if (File.Exists(target) || Directory.Exists(target))
        {
            StatusText.Text = L.T("fileops.moveExists", "{0} was not moved: there is one with this name in “{1}”", name, Path.GetFileName(folder));
            return false;
        }

        return await MoveAsync(path, target);
    }

    private async Task<bool> CopyIntoAsync(string path, string folder)
    {
        var name = Path.GetFileName(path);
        if (!FileOperations.FitsInto(path, folder))
        {
            StatusText.Text = L.T("fileops.intoItself", "{0}: a folder cannot go into itself", name);
            return false;
        }

        try
        {
            var (target, skipped) = await Task.Run(() =>
            {
                var free = FileOperations.FreePath(folder, name);
                return (free, FileOperations.Copy(path, free));
            });
            SelectInTree(target);
            StatusText.Text = skipped.Count == 0
                ? L.T("fileops.pasted", "Copied: {0}", Path.GetFileName(target))
                : L.T("fileops.pastedWithoutLinks", "Copied: {0}, without the links in it: {1}", Path.GetFileName(target), skipped.Count);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            RefreshTree(); // a folder may be there in part
            StatusText.Text = L.T("fileops.copyFailed", "Could not copy {0}: {1}", name, e.Message);
            return false;
        }
    }

    // ---------- New ----------

    private async Task NewFileAsync(string? folder)
    {
        if (folder is null)
        {
            // No project: the system's dialog asks for the place too.
            var picked = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = L.T("fileops.newFile.title", "New File") });
            if (picked?.TryGetLocalPath() is { } place)
            {
                // The dialog has asked about replacing a file; an existing one is opened as it is, not emptied.
                await CreateAndOpenAsync(place);
            }

            return;
        }

        if (await AskNameAsync(L.T("fileops.newFile.title", "New File"), NewItemLabel(folder), "", 0, L.T("fileops.create", "Create"),
                name => FileOperations.CheckNew(folder, name)) is { } name)
        {
            await CreateAndOpenAsync(FileOperations.PathOf(folder, name));
        }
    }

    private async Task CreateAndOpenAsync(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                await Task.Run(() => FileOperations.CreateFile(path));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = L.T("backups.createFailed", "Could not create {0}: {1}", Path.GetFileName(path), e.Message);
            return;
        }

        SelectInTree(path);
        await OpenFileAsync(path, activate: true);
    }

    private async Task NewFolderAsync(string? folder)
    {
        if (folder is null)
        {
            StatusText.Text = L.T("tree.noFolder", "No folder is open. Click “Open Folder” or Ctrl+O.");
            return;
        }

        if (await AskNameAsync(L.T("fileops.newFolder.title", "New Folder"), NewItemLabel(folder), "", 0, L.T("fileops.create", "Create"),
                name => FileOperations.CheckNew(folder, name)) is not { } name)
        {
            return;
        }

        var path = FileOperations.PathOf(folder, name);
        try
        {
            Directory.CreateDirectory(path);
            SelectInTree(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = L.T("backups.createFailed", "Could not create {0}: {1}", name, e.Message);
        }
    }

    private string NewItemLabel(string folder) =>
        L.T("fileops.new.label", "In “{0}”. Folders can be part of the name: components/button.ts",
            _tree.RootPath is { } root && FileOperations.Follow(folder, root, root) is not null && !string.Equals(folder, root, StringComparison.OrdinalIgnoreCase)
                ? Path.GetRelativePath(root, folder)
                : Path.GetFileName(folder) is { Length: > 0 } name ? name : folder);

    /// <summary>Asks until the name is right or the user gives up (null). The reason stands above the field, what was typed stays.</summary>
    private async Task<string?> AskNameAsync(string title, string label, string text, int selected, string ok, Func<string, NameProblem?> check)
    {
        var message = label;
        while (true)
        {
            var dialog = new InputDialog(title, message, text, ok);
            if (selected > 0)
            {
                var length = selected;
                dialog.Opened += (_, _) =>
                {
                    // Only the name, without the extension, so typing keeps it.
                    if (dialog.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } box)
                    {
                        box.SelectionStart = 0;
                        box.SelectionEnd = length;
                    }
                };
            }

            if (await dialog.ShowDialog<string?>(this) is not { } name)
            {
                return null;
            }

            if (check(name) is not { } problem)
            {
                return name;
            }

            message = Describe(problem, name) + "\n\n" + label;
            text = name;
            selected = 0;
        }
    }

    private static string Describe(NameProblem problem, string name) => problem switch
    {
        NameProblem.Exists => L.T("fileops.problem.exists", "“{0}” already exists.", name),
        NameProblem.Reserved => L.T("fileops.problem.reserved", "Windows keeps the name “{0}” for a device.", name),
        NameProblem.EndsWithDotOrSpace => L.T("fileops.problem.end", "A name cannot end with a dot or a space."),
        NameProblem.Empty => L.T("fileops.problem.empty", "A part of the name is empty."),
        _ => L.T("fileops.problem.character", "A name cannot contain \\ / : * ? \" < > |"),
    };

    /// <summary>The tree is read again at once, without waiting for the folder watcher.</summary>
    private void SelectInTree(string path)
    {
        RefreshTree();
        if (_tree.Reveal(path) is { } row)
        {
            FileList.SelectedItem = row;
            FileList.ScrollIntoView(row);
        }
    }

    // ---------- Rename ----------

    private async Task RenameAsync(string path)
    {
        var old = Path.GetFileName(path);
        var stem = Directory.Exists(path) ? old.Length : Path.GetFileNameWithoutExtension(old).Length;
        if (await AskNameAsync(L.T("fileops.rename.title", "Rename"), L.T("fileops.rename.label", "The new name of “{0}”:", old), old,
                stem, L.T("fileops.rename.ok", "Rename"), name => FileOperations.CheckRename(path, name)) is { } name && name != old)
        {
            await MoveAsync(path, FileOperations.Renamed(path, name));
        }
    }

    /// <summary>How long a language server may think about the imports: the user waits for the file to move.</summary>
    private static readonly TimeSpan MoveEditsTimeout = TimeSpan.FromSeconds(10);

    private async Task<bool> MoveAsync(string from, string to)
    {
        // Before the move the server still sees who imports the file; applied after it, so a failed move changes nothing.
        StatusText.Text = L.T("fileops.moving", "{0}: moving…", Path.GetFileName(from));
        using var timeout = new CancellationTokenSource(MoveEditsTimeout);
        var edits = await _editorService.MoveEditsAsync(from, to, timeout.Token);
        try
        {
            await Task.Run(() => FileOperations.Move(from, to));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = L.T("fileops.rename.failed", "Could not rename {0}: {1}", Path.GetFileName(from), e.Message);
            return false;
        }

        await FollowInTabsAsync(from, to);
        _breakpoints.Move(from, to); // after the unsaved edits are in the new tabs: putting them there must not shift the lines
        SelectInTree(to);
        var edited = edits.Count == 0 ? 0 : await ApplyWorkspaceEditAsync(new WorkspaceEdit(
            edits.Select(e => e with { FilePath = FileOperations.Follow(e.FilePath, from, to) ?? e.FilePath }).ToList()));
        var names = string.Equals(Path.GetDirectoryName(from), Path.GetDirectoryName(to), StringComparison.OrdinalIgnoreCase)
            ? L.T("fileops.renamed", "Renamed: {0} → {1}", Path.GetFileName(from), Path.GetFileName(to))
            : L.T("fileops.moved", "{0} is in “{1}” now", Path.GetFileName(to), Path.GetFileName(Path.GetDirectoryName(to)));
        StatusText.Text = edited == 0 ? names : names + " · " + L.T("fileops.importsUpdated", "imports updated, files to save: {0}", edited);
        return true;
    }

    private IEnumerable<EditorTab> TabsUnder(string path) => _tabs.Where(t => PathShown(t) is { } shown && FileOperations.Follow(shown, path, path) is not null);

    private static string? PathShown(EditorTab tab) => tab switch
    {
        { Kind: TabKind.File } => tab.FilePath,
        { ViewKey: { } key } when key.StartsWith(ImageTabPrefix, StringComparison.Ordinal) => key[ImageTabPrefix.Length..],
        _ => null,
    };

    /// <summary>
    /// The language, the highlighting and the language server go by the path, so the file is opened anew in the same
    /// place of the same half, with the edits that were not saved (as one step of undo).
    /// </summary>
    private async Task FollowInTabsAsync(string from, string to)
    {
        var focused = _active;
        foreach (var old in OnePerFile(TabsUnder(from)).ToList())
        {
            var path = FileOperations.Follow(PathShown(old)!, from, to)!;
            var places = new[] { old, old.Twin }.OfType<EditorTab>()
                .Select(t => (Tab: t, Group: t.Group!, Shown: ReferenceEquals(t.Group!.Active, t), Focused: ReferenceEquals(t, focused))).ToList();
            foreach (var place in places.Where(p => p.Shown))
            {
                StorePosition(place.Tab);
            }

            await OpenFileAsync(path, activate: false, again: true);
            if (_tabs.LastOrDefault(t => PathShown(t) is { } shown && string.Equals(shown, path, StringComparison.OrdinalIgnoreCase) && !places.Any(p => ReferenceEquals(p.Tab, t))) is not { } opened)
            {
                continue; // could not be read: the old tab keeps the text
            }

            if (old is { IsDirty: true, Document: { } edited } && opened.Document is { } document)
            {
                var (offset, length, replacement) = Atoll.Core.Files.TextChange.Between(document.Text, edited.Text);
                document.Replace(offset, length, replacement);
            }

            foreach (var place in places)
            {
                var tab = ReferenceEquals(place.Tab, old) ? opened : opened.CreateTwin();
                tab.CaretOffset = place.Tab.CaretOffset;
                tab.ScrollOffset = place.Tab.ScrollOffset;
                tab.FoldedStarts = place.Tab.FoldedStarts;
                var index = place.Group.Tabs.IndexOf(place.Tab);
                if (ReferenceEquals(tab, opened))
                {
                    MoveTabToGroup(tab, place.Group, activate: false, index);
                }
                else
                {
                    AddTab(tab, place.Group, index);
                }

                if (place.Shown)
                {
                    InGroup(place.Group, () => Activate(tab));
                }

                if (place.Focused)
                {
                    focused = tab;
                }
            }

            foreach (var place in places)
            {
                RemoveTab(place.Tab);
            }

            _closedTabs.Forget(PathShown(old)!); // not closed, only renamed
        }

        if (focused is not null && _tabs.Contains(focused) && !ReferenceEquals(focused, _active))
        {
            Activate(focused);
        }

        SaveSession();
    }

    // ---------- Delete ----------

    private async Task DeleteAsync(string path)
    {
        var name = Path.GetFileName(path);
        var text = Directory.Exists(path)
            ? L.T("fileops.delete.folder", "“{0}” and everything in it will be moved to the Recycle Bin.", name)
            : L.T("fileops.delete.file", "“{0}” will be moved to the Recycle Bin.", name);
        if (TabsUnder(path).Any(t => t.IsDirty))
        {
            text += "\n" + L.T("fileops.delete.unsaved", "There are unsaved edits: they stay only in the file's history.");
        }

        if (await new ConfirmDialog(L.T("fileops.delete.title", "Delete?"), text, saveText: L.T("tree.delete", "Delete"), discardText: null)
                .ShowDialog<ConfirmResult>(this) == ConfirmResult.Save)
        {
            await DeleteNowAsync(path);
        }
    }

    private async Task DeleteNowAsync(string path)
    {
        var name = Path.GetFileName(path);
        try
        {
            if (!await OnShellThreadAsync(owner => FileOperations.MoveToRecycleBin(path, owner)))
            {
                return;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A folder may have gone in part: the tree shows what is left.
            RefreshTree();
            StatusText.Text = L.T("fileops.delete.failed", "Could not delete {0}: {1}", name, e.Message);
            return;
        }

        foreach (var tab in TabsUnder(path).ToList())
        {
            RecordUnsaved(tab);
            RemoveTab(tab);
        }

        RefreshTree();
        RefreshDeletedFiles();
        StatusText.Text = L.T("fileops.deleted", "{0} is in the Recycle Bin", name);
    }

    /// <summary>The shell wants a thread of its own kind (STA), and it takes its time: a big folder, a window of its own.</summary>
    private Task<bool> OnShellThreadAsync(Func<IntPtr, bool> action)
    {
        var owner = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                done.SetResult(action(owner));
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        }) { IsBackground = true, Name = "Windows shell" };
        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();
        return done.Task;
    }

    // ---------- Save As ----------

    private async Task SaveAsAsync()
    {
        if (_active is not { Kind: TabKind.File, FilePath: { } path } tab)
        {
            return;
        }

        var folder = Path.GetDirectoryName(path) is { } dir ? await StorageProvider.TryGetFolderFromPathAsync(dir) : null;
        var picked = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("fileops.saveAs.title", "Save As"),
            SuggestedFileName = Path.GetFileName(path),
            SuggestedStartLocation = folder,
        });
        if (picked?.TryGetLocalPath() is { } target)
        {
            await SaveAsAsync(tab, target);
        }
    }

    /// <summary>
    /// Writes the text of a tab to another file and opens that one in its place. The first file stays as it is on the
    /// disk; edits it did not get are in its history.
    /// </summary>
    private async Task SaveAsAsync(EditorTab tab, string target)
    {
        if (string.Equals(tab.FilePath, target, StringComparison.OrdinalIgnoreCase))
        {
            await SaveAsync(tab);
            return;
        }

        if (tab is not { Document: { } document, Format: { } format } || !_tabs.Contains(tab))
        {
            return;
        }

        if (FileTab(target) is { IsDirty: true } other)
        {
            StatusText.Text = L.T("fileops.saveAs.open", "{0} is open and has unsaved edits: save or close it first", other.Title);
            return;
        }

        var text = document.Text;
        try
        {
            await Task.Run(() =>
            {
                RecordBeforeOverwriting(target, known: null);
                TextFile.Save(target, text, format);
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = L.T("files.saveFailed", "Could not save {0}: {1}", Path.GetFileName(target), e.Message);
            return;
        }

        _history.Add(target, VersionKind.Saved, () => TextFile.Encode(text, format));
        RefreshTree();
        FileSaved?.Invoke(target);
        if (FileTab(target) is { } open)
        {
            await CheckOpenFilesOnDiskAsync();
            Activate(open);
        }
        else
        {
            var caret = ReferenceEquals(tab, _active) ? Editor.CaretOffset : tab.CaretOffset;
            await OpenFileAsync(target, activate: true);
            if (_active is { FilePath: { } now, Document: { } opened } && string.Equals(now, target, StringComparison.OrdinalIgnoreCase))
            {
                Editor.CaretOffset = Math.Clamp(caret, 0, opened.TextLength);
                BringCaretToView();
            }
        }

        if (tab.Twin is null)
        {
            RecordUnsaved(tab);
        }

        RemoveTab(tab);
        StatusText.Text = L.T("files.saved", "Saved: {0}", Path.GetFileName(target));
    }

    // ---------- For tests/Atoll.App.Tests ----------

    internal Task CreateForTestsAsync(string path) => CreateAndOpenAsync(path);

    internal Task<bool> MoveForTestsAsync(string from, string to) => MoveAsync(from, to);

    internal Task<bool> MoveIntoForTestsAsync(string path, string folder) => MoveIntoAsync(path, folder);

    internal Task ToClipboardForTestsAsync(string path, bool cut) => ToClipboardAsync(path, cut);

    internal Task PasteForTestsAsync(string folder) => PasteAsync(folder);

    internal Sdk.IEditorService EditorServiceForTests => _editorService;

    internal Task SaveAsForTestsAsync(string target) => SaveAsAsync(_active!, target);

    internal Task DeleteForTestsAsync(string path) => DeleteNowAsync(path);

    internal void TypeForTests(string text)
    {
        Editor.Document.Insert(Editor.CaretOffset, text);
        Editor.CaretOffset = Editor.Document.TextLength;
    }

    internal Task RenameInTreeForTestsAsync(string from, string to) => BackToTreeAsync(() => MoveAsync(from, to));

    internal Task DeleteInTreeForTestsAsync(string path) => BackToTreeAsync(() => DeleteNowAsync(path));

    internal string? FocusedRowForTests => IsTreeFocused() ? SelectedRow?.Name : null;

    internal bool FocusRowForTests(string path)
    {
        SelectInTree(path);
        return FocusTree(0);
    }

    internal void UndoForTests() => Editor.Undo();

    internal Core.Debugging.BreakpointStore BreakpointsForTests => _breakpoints;

    internal (string? Path, string? Text, bool Dirty, int Caret) ActiveForTests => (_active?.FilePath, _active?.Document?.Text, _active?.IsDirty == true, Editor.CaretOffset);

    internal IReadOnlyList<string> OpenPathsForTests => _tabs.Select(PathShown).OfType<string>().ToList();

    internal IReadOnlyList<string> OpenTitlesForTests => _tabs.Select(t => t.Title).ToList();

    internal IReadOnlyList<string> TreeForTests => _tree.Rows.Select(r => r.Name).ToList();
}
