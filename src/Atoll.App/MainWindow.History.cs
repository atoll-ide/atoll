using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Atoll.App.Editor;
using Atoll.App.UI;
using Atoll.App.Workspace;
using Atoll.Core.Files;
using Atoll.Core.Localization;
using Atoll.Core.Settings;
using Atoll.Sdk;

namespace Atoll.App;

/// <summary>
/// The local history of files (<see cref="FileHistory"/>): what is recorded and when, the "File History" and
/// "Deleted Files" tabs, bringing a version back.
/// </summary>
public partial class MainWindow
{
    private const long MaxHistoryBytes = 200L << 20;

    /// <summary>Old versions are dropped once the start is over: it reads every list of versions.</summary>
    private static readonly TimeSpan PruneAfterStart = TimeSpan.FromSeconds(30);

    private readonly FileHistory _history = new(Path.Combine(SettingsStore.Folder, "history"));

    private const string DeletedFilesTab = "deleted-files";

    private DeletedFilesView? _deletedFiles;

    /// <summary>Files of the folder appeared or went: the list of deleted ones, if it is on the screen.</summary>
    private void RefreshDeletedFiles()
    {
        if (_deletedFiles is { IsEffectivelyVisible: true } view)
        {
            view.Refresh();
        }
    }

    private void InitHistory()
    {
        Command("file.history", L.T("command.file.history", "File History"), null, () => ShowHistory(_active?.FilePath), () => _active is { Kind: TabKind.File });
        Command("file.deleted", L.T("command.file.deleted", "Deleted Files"), null, ShowDeletedFiles, () => _tree.RootPath is not null);
        FileList.ContextRequested += OnTreeContextRequested;

        Opened += (_, _) => DispatcherTimer.RunOnce(PruneHistory, PruneAfterStart);
        Closed += (_, _) => _history.Flush(TimeSpan.FromSeconds(3)); // the last save must not be lost with the process
    }

    private void PruneHistory() => _history.Prune(TimeSpan.FromDays(EditorPrefs.FileHistoryDays), MaxHistoryBytes);

    // ---------- What is recorded ----------

    /// <summary>The first version: how the file was before anything is done to it here.</summary>
    private void RecordOpened(string path, byte[] bytes, FileStamp? stamp) => _history.Add(path, VersionKind.Opened, () => bytes, stamp?.LastWriteUtc);

    /// <summary>
    /// The file on the disk is about to be overwritten and the history may not have it: someone changed it
    /// meanwhile, or the history was turned on after it was opened.
    /// </summary>
    private void RecordBeforeOverwriting(string path, FileStamp? known)
    {
        if (!_history.Enabled || FileStamp.Of(path) is not { Length: <= FileHistory.MaxFileSize } now || (now == known && _history.Versions(path).Count > 0))
        {
            return;
        }

        try
        {
            var bytes = File.ReadAllBytes(path);
            _history.Add(path, VersionKind.External, () => bytes, now.LastWriteUtc);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not readable: saving will say what is wrong.
        }
    }

    /// <summary>Edits that are about to be thrown away.</summary>
    private void RecordUnsaved(EditorTab tab)
    {
        if (tab is { Kind: TabKind.File, IsDirty: true, FilePath: { } path, Document: { } document, Format: { } format, IsLarge: false })
        {
            var text = document.Text;
            _history.Add(path, VersionKind.Unsaved, () => TextFile.Encode(text, format));
        }
    }

    // ---------- Tabs ----------

    private void ShowHistory(string? path)
    {
        if (path is null)
        {
            return;
        }

        ((IIdeHost)this).OpenView("history:" + path.ToLowerInvariant(), L.T("history.tab", "History: {0}", Path.GetFileName(path)), new HistoryView(path, new HistoryViewHost(
            _history,
            Current: () => CurrentText(path),
            Restore: version => _ = RestoreVersionAsync(path, version),
            OpenDiff: (version, diff) => ((IIdeHost)this).OpenDiff($"history-diff:{path}:{version.Hash}", $"{Path.GetFileName(path)} · {version.TimeUtc.ToLocalTime():HH:mm}", path, diff))));
    }

    /// <summary>The text in the editor, else on the disk; "" for a file that is gone.</summary>
    private string CurrentText(string path)
    {
        if (FileTab(path)?.Document is { } document)
        {
            return document.Text;
        }

        try
        {
            return File.Exists(path) ? TextFile.Read(path).Text : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private void ShowDeletedFiles()
    {
        if (_tree.RootPath is not { } root)
        {
            StatusText.Text = L.T("history.noFolder", "Open a folder to see the files deleted from it");
            return;
        }

        ((IIdeHost)this).CloseView(DeletedFilesTab); // it may be of another folder
        _deletedFiles = new DeletedFilesView(root, _history,
            restore: file => _ = RestoreVersionAsync(file.Path, file.Last),
            showHistory: file => ShowHistory(file.Path));
        ((IIdeHost)this).OpenView(DeletedFilesTab, L.T("history.deleted.tab", "Deleted Files"), _deletedFiles);
    }

    /// <summary>
    /// Puts a version in the place of the file, byte for byte. What is there now goes to the history first, so this can
    /// be taken back too; in an open tab Ctrl+Z works as well.
    /// </summary>
    private async Task RestoreVersionAsync(string path, FileVersion version)
    {
        var name = Path.GetFileName(path);
        var wasGone = !File.Exists(path);
        if (await Task.Run(() => _history.Read(version)) is not { } bytes)
        {
            StatusText.Text = L.T("history.damaged", "{0}: this version cannot be read any more", name);
            return;
        }

        try
        {
            if (FileTab(path) is { Document: { } document } tab)
            {
                RecordUnsaved(tab);
                var content = TextFile.Decode(bytes);
                var (offset, length, replacement) = TextChange.Between(document.Text, content.Text);
                document.Replace(offset, length, replacement);
                foreach (var same in _tabs.Where(t => ReferenceEquals(t.Document, document)))
                {
                    same.Format = content.Format; // the encoding and the BOM are part of the version
                }

                if (!await SaveAsync(tab, formatFirst: false, VersionKind.Restored))
                {
                    return; // it has said why
                }

                UpdateView();
            }
            else
            {
                await Task.Run(() =>
                {
                    RecordBeforeOverwriting(path, known: null);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    TextFile.Save(path, bytes);
                });
                _history.Add(path, VersionKind.Restored, () => bytes);
                FileSaved?.Invoke(path);
                RefreshTree();
                RefreshDeletedFiles();
            }

            StatusText.Text = wasGone
                ? L.T("history.fileRestored", "{0} is back: {1}", name, path)
                : L.T("history.restored", "{0}: the version of {1} is back; the one before it is in the history", name, version.TimeUtc.ToLocalTime().ToString("g", L.Culture));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = L.T("files.saveFailed", "Could not save {0}: {1}", name, e.Message);
        }
    }

    // ---------- The menu of the file tree ----------

    private void OnTreeContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var row = (e.Source as Control)?.DataContext as FileTreeRow ?? FileList.SelectedItem as FileTreeRow;
        if (row is null || _tree.RootPath is not { } root)
        {
            return;
        }

        e.Handled = true;
        FileList.SelectedItem = row;
        var menu = new ContextMenu();
        void Item(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        if (!row.IsDirectory)
        {
            Item(L.T("tree.open", "Open"), () => _ = OpenFileAsync(row.FullPath, activate: true));
            Item(L.T("command.file.history", "File History"), () => ShowHistory(row.FullPath));
            menu.Items.Add(new Separator());
        }

        Item(L.T("tabs.copyPath", "Copy Path"), () => _ = CopyTextAsync(row.FullPath));
        Item(L.T("tabs.copyRelativePath", "Copy Relative Path"), () => _ = CopyTextAsync(Path.GetRelativePath(root, row.FullPath).Replace('\\', '/')));
        menu.Items.Add(new Separator());
        Item(L.T("command.file.deleted", "Deleted Files"), ShowDeletedFiles);
        menu.Open(FileList);
    }
}
