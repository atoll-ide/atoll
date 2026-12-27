using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using Atoll.App.Editor;
using Atoll.Core.Files;
using Atoll.Core.Settings;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Unsaved edits survive a crash or a power cut: a dirty file's text is copied to %APPDATA%\Atoll\backups
/// at most every <see cref="BackupDelay"/> while it is edited; the copy goes when the file is saved or its edits
/// are thrown away. Closing the window still asks "save?" (the owner's choice): closing properly leaves no
/// copies. The next start restores what a crashed IDE left (see <see cref="UnsavedBackups"/>).
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan BackupDelay = TimeSpan.FromSeconds(1.5);

    private UnsavedBackups? _backups;
    private readonly HashSet<TextDocument> _backupDue = new();
    private DispatcherTimer? _backupTimer;

    private void InitBackups()
    {
        try
        {
            _backups = new UnsavedBackups(Path.Combine(SettingsStore.Folder, "backups"));
            WindowLink.Windows.Update(w => w with { Backups = Path.GetFileName(_backups.Folder) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _backups = null; // no copies this time: editing works as before
            return;
        }

        _backupTimer = new DispatcherTimer { Interval = BackupDelay };
        _backupTimer.Tick += (_, _) => WriteDueBackups();
        Closed += (_, _) =>
        {
            _backupTimer.Stop();
            _backups?.Dispose(); // every unsaved file was decided on (saved or thrown away)
            _backups = null;
        };
    }

    /// <summary>
    /// A file's unsaved state changed (<see cref="SetDirty"/>): an edited file gets a copy soon (the timer is not
    /// restarted by every key, so typing on does not postpone it), a clean one loses its copy.
    /// </summary>
    private void OnDirtyChanged(TextDocument document, bool dirty)
    {
        if (_backups is null)
        {
            return;
        }

        if (dirty)
        {
            _backupDue.Add(document);
            if (_backupTimer is { IsEnabled: false } timer)
            {
                timer.Start();
            }

            return;
        }

        _backupDue.Remove(document);
        if (PathOf(document) is { } path)
        {
            DeleteBackup(path);
        }
    }

    /// <summary>The file's tab is gone and its edits with it (the user chose not to save).</summary>
    private void DeleteBackup(string path)
    {
        if (_backups is { } backups)
        {
            _ = Task.Run(() => backups.Delete(path));
        }
    }

    private void WriteDueBackups()
    {
        _backupTimer?.Stop();
        if (_backups is not { } backups)
        {
            return;
        }

        foreach (var document in _backupDue.ToList())
        {
            _backupDue.Remove(document);
            if (PathOf(document) is not { } path || document.UndoStack.IsOriginalFile)
            {
                continue; // closed, or saved meanwhile
            }

            // A snapshot is cheap (the rope is shared) and safe to read on another thread: a 50 MB file is
            // turned into text and written there, typing goes on.
            var snapshot = document.CreateSnapshot();
            _ = Task.Run(() =>
            {
                try
                {
                    backups.Write(path, snapshot.WriteTextTo);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The disk is full or the folder is gone: the next edit tries again.
                }
            });
        }
    }

    private string? PathOf(TextDocument document) =>
        _tabs.FirstOrDefault(t => t.Kind == TabKind.File && ReferenceEquals(t.Document, document))?.FilePath;

    /// <summary>
    /// After the session is back: the edits a crashed IDE did not save are put into their files' tabs (unsaved,
    /// undo goes back to the disk version). A file changed or deleted on disk since is asked about.
    /// </summary>
    /// <returns>How many files got their edits back.</returns>
    private async Task<int> RestoreBackupsAsync()
    {
        if (_backups is not { } store)
        {
            return 0;
        }

        IReadOnlyList<OrphanBackups> orphans;
        try
        {
            // Every window brings back its own; the first one also those nobody else was started for.
            var plan = WindowLink.Plan;
            var ofOthers = plan.Start.Select(w => w.Backups).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            orphans = await Task.Run(() => store.FindOrphans(name => plan.IsFirst ? !ofOthers.Contains(name) : plan.Backups.Contains(name)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        // One file left by two crashed IDEs: the newest copy wins.
        var restored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var orphan in orphans)
        {
            foreach (var backup in orphan.Backups.Where(b => restored.Add(Path.GetFullPath(b.Path))))
            {
                if (await RestoreBackupAsync(backup))
                {
                    count++;
                }
            }

            orphan.Discard(); // what was restored is kept again by this IDE (its tab is unsaved now)
        }

        return count;
    }

    private async Task<bool> RestoreBackupAsync(UnsavedBackup backup)
    {
        var name = Path.GetFileName(backup.Path);
        if (!File.Exists(backup.Path))
        {
            var answer = await ShowBanner("restore:" + backup.Path,
                L.T("backups.fileGone", "Unsaved edits of “{0}” were left after a crash, but the file itself is gone ({1}).", name, backup.Path),
                [L.T("backups.createFile", "Create the File with the Edits"), L.T("backups.discard", "Discard the Edits")]);
            if (answer != 0)
            {
                return false;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(backup.Path)!);
                await File.WriteAllTextAsync(backup.Path, backup.Text, new System.Text.UTF8Encoding(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = L.T("backups.createFailed", "Could not create {0}: {1}", name, ex.Message);
                return false;
            }

            await OpenFileAsync(backup.Path, activate: true);
            return true;
        }

        if (backup.DiskChanged)
        {
            var answer = await ShowBanner("restore:" + backup.Path,
                L.T("backups.fileChanged", "Unsaved edits of “{0}” were left after a crash, and the file on disk has changed since. What to keep?", name),
                [L.T("backups.mine", "My Edits"), L.T("backups.disk", "The Version on Disk")]);
            if (answer != 0)
            {
                return false;
            }
        }

        await OpenFileAsync(backup.Path, activate: false);
        if (FileTab(backup.Path) is not { Document: { } document } tab || document.Text == backup.Text)
        {
            return false;
        }

        // One undoable edit: Ctrl+Z goes back to the file as it is on disk.
        document.Replace(0, document.TextLength, backup.Text);
        Activate(tab);
        return true;
    }
}
