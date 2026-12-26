using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Atoll.App.Editor;
using Atoll.Core.Files;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Open files changed on disk by someone else — Claude Code or another agent in a terminal, a script, another
/// editor. Every file tab remembers the file's stamp from when it was read or saved; when the folder watcher sees a
/// write, or the window gets focus back, the stamps are compared. A tab without unsaved edits takes the new text
/// at once (as one undoable change, the caret stays); a tab with unsaved edits gets a strip: load the disk's text
/// or keep the editor's. So a later save never silently overwrites what was written meanwhile.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<string, FileStamp> _diskStamps = new(StringComparer.OrdinalIgnoreCase);
    private bool _checkingDisk;
    private bool _checkDiskAgain;

    /// <summary>The file as it is on disk now is what the tab holds (after reading or saving it).</summary>
    private void RememberDiskStamp(string path, FileStamp? stamp = null)
    {
        if ((stamp ?? FileStamp.Of(path)) is { } known)
        {
            _diskStamps[path] = known;
        }
        else
        {
            _diskStamps.Remove(path);
        }
    }

    private void ForgetDiskStamp(string path)
    {
        if (!_tabs.Any(t => t.Kind == TabKind.File && string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase)))
        {
            _diskStamps.Remove(path);
            CloseBanner(DiskBannerId(path), -1);
        }
    }

    private static string DiskBannerId(string path) => "disk:" + path.ToLowerInvariant();

    /// <summary>Compares every open file with the disk; a call while one runs makes it go round once more.</summary>
    private async Task CheckOpenFilesOnDiskAsync()
    {
        if (_checkingDisk)
        {
            _checkDiskAgain = true;
            return;
        }

        _checkingDisk = true;
        try
        {
            do
            {
                _checkDiskAgain = false;
                foreach (var tab in OnePerFile(_tabs.Where(t => t is { Kind: TabKind.File, FilePath: not null, Document: not null })).ToList())
                {
                    await CheckOnDiskAsync(tab);
                }
            }
            while (_checkDiskAgain);
        }
        finally
        {
            _checkingDisk = false;
        }
    }

    private async Task CheckOnDiskAsync(EditorTab tab)
    {
        var path = tab.FilePath!;
        var now = await Task.Run(() => FileStamp.Of(path));
        if (now is null || _diskStamps.TryGetValue(path, out var known) && known == now)
        {
            return; // unchanged, or deleted (the tab keeps its text and saving writes it back)
        }

        string text;
        try
        {
            text = await Task.Run(() =>
            {
                var bytes = File.ReadAllBytes(path);
                _history.Add(path, VersionKind.External, () => bytes);
                return TextFile.Decode(bytes).Text;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // still being written: the next event or the next focus looks again
        }

        if (!_tabs.Contains(tab) || tab.Document is not { } document)
        {
            return;
        }

        _diskStamps[path] = now.Value;
        if (text == document.Text)
        {
            CloseBanner(DiskBannerId(path), -1);
            if (tab.IsDirty)
            {
                document.UndoStack.MarkAsOriginalFile(); // the edits are what the disk has now
                SetDirty(document, false);
            }

            return;
        }

        if (!tab.IsDirty)
        {
            TakeDiskText(tab, text);
            StatusText.Text = L.T("files.reloaded", "{0} changed on disk and was reloaded · Ctrl+Z brings back the previous text", tab.Title);
            return;
        }

        var answer = await ShowBanner(DiskBannerId(path),
            L.T("files.changedOnDisk", "{0} changed on disk, and the editor has unsaved edits of it.", tab.Title),
            [L.T("files.changedOnDisk.load", "Load from Disk"), L.T("files.changedOnDisk.keep", "Keep Mine")],
            L.T("files.changedOnDisk.details", "“Load from Disk” replaces the editor's text with the file's (Ctrl+Z brings your edits back). “Keep Mine” leaves your edits; saving then overwrites the file.\n{0}", path));
        if (answer == 0 && _tabs.Contains(tab))
        {
            try
            {
                var latest = await Task.Run(() => (Stamp: FileStamp.Of(path), Text: TextFile.Read(path).Text));
                RecordUnsaved(tab); // Ctrl+Z brings the edits back only while the tab is open
                TakeDiskText(tab, latest.Text);
                RememberDiskStamp(path, latest.Stamp);
                StatusText.Text = L.T("files.loadedFromDisk", "{0}: the text from disk is loaded", tab.Title);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = L.T("files.loadFailed", "Could not read {0}: {1}", tab.Title, ex.Message);
            }
        }
    }

    /// <summary>Puts the disk's text into the tab as one change of only the part that differs, and marks it saved.</summary>
    private void TakeDiskText(EditorTab tab, string text)
    {
        var document = tab.Document!;
        var (offset, length, replacement) = TextChange.Between(document.Text, text);
        document.Replace(offset, length, replacement);
        document.UndoStack.MarkAsOriginalFile();
        SetDirty(document, false);
    }
}
