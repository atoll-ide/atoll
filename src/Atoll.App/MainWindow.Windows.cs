using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Atoll.App.Editor;
using Atoll.App.Theme;
using Atoll.App.UI;
using Atoll.Core.Commands;
using Atoll.Core.Localization;
using Atoll.Core.Network;
using Atoll.Core.Settings;
using Atoll.Core.Windows;

namespace Atoll.App;

/// <summary>
/// Several windows: each is a process of its own with one project (<see cref="WindowLink"/>). Opening a project in this
/// window or in a new one, tabs by project (<see cref="ProjectSessions"/>), settings changed in another window, and
/// closing all windows together for a restart or an update.
/// </summary>
public partial class MainWindow
{
    private readonly ProjectSessions _sessions = Startup.Sessions;
    private FileSystemWatcher? _settingsWatcher;
    private DispatcherTimer? _settingsTimer;
    private bool _switchingProject;
    private bool _closingAll;
    private bool _shutdown;

    /// <summary>After the session is restored: the files of this start, then the messages of other windows and starts.</summary>
    private void InitWindows()
    {
        OpenPaths(WindowLink.Plan.Files);
        WindowLink.Attach(
            message => Dispatcher.UIThread.Post(() => OnWindowMessage(message)),
            () => Dispatcher.UIThread.InvokeAsync(PrepareToCloseAsync),
            close => Dispatcher.UIThread.Post(() => FinishClosingAll(close)));
        WatchSettings();
        foreach (var window in WindowLink.Plan.Start)
        {
            StartWindow(window);
        }
    }

    private void InitWindowCommands()
    {
        Command("window.new", L.T("command.window.new", "New Window"), "Ctrl+Shift+N", () => StartWindow(new WindowToStart(null)));
        Command("window.closeAll", L.T("command.window.closeAll", "Close All Windows (They Open Again at the Next Start)"), null, () => _ = CloseAllWindowsAsync(() => { }));
        Activated += (_, _) => WindowLink.Windows.Update(w => w with { ActivatedUtc = DateTime.UtcNow });
        Closed += (_, _) =>
        {
            _settingsWatcher?.Dispose();
            WindowLink.End(_shutdown);
        };
    }

    private void StartWindow(WindowToStart window)
    {
        try
        {
            WindowLink.Open(window);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            StatusText.Text = L.T("windows.notStarted", "Could not open a new window: {0}", e.Message);
        }
    }

    private void OnWindowMessage(WindowMessage message)
    {
        switch (message.Kind)
        {
            case WindowMessage.Open:
                OpenPaths(message.Paths);
                BringToFront();
                break;
            case WindowMessage.Refresh:
                RefreshInstalled();
                break;
        }
    }

    // ---------- Projects ----------

    /// <summary>
    /// Opens a project in this window. The tabs of the one before are kept for it and closed; those of the new one come
    /// back. A project another window has open is shown there.
    /// </summary>
    private async Task OpenProjectAsync(string path)
    {
        if (_switchingProject || _restoringSession)
        {
            return;
        }

        if (WindowLink.Windows.Others().FirstOrDefault(w => w.Has(path)) is { } there
            && await Task.Run(() => WindowLink.Tell(there, new WindowMessage(WindowMessage.Open, []))))
        {
            return;
        }

        _switchingProject = true;
        try
        {
            if (_tree.RootPath is { } current)
            {
                if (WindowInfo.SamePath(current, path))
                {
                    OpenFolder(path);
                    SaveSession();
                    return;
                }

                if (!await CloseProjectTabsAsync())
                {
                    return;
                }
            }

            _sessions.Load(path, _settings, onlyFiles: true);
            await RestoreSessionAsync();
        }
        finally
        {
            _switchingProject = false;
        }
    }

    /// <summary>False: the user went back.</summary>
    private async Task<bool> CloseProjectTabsAsync()
    {
        SaveSession();
        if (!await ConfirmUnsavedAsync(L.T("files.unsavedOnSwitch.text", "Changed: {0}. Save them before opening another folder?")))
        {
            return false;
        }

        _restoringSession = true; // the tabs going away one by one are not the project's new state
        try
        {
            foreach (var tab in _tabs.Where(t => t.Kind != TabKind.Settings).ToList())
            {
                RemoveTab(tab);
            }

            _closedTabs.Clear();
        }
        finally
        {
            _restoringSession = false;
        }

        return true;
    }

    // ---------- Settings changed in another window ----------

    private void WatchSettings()
    {
        SettingsStore.ChangedElsewhere += OnSettingsChangedElsewhere;
        Closed += (_, _) => SettingsStore.ChangedElsewhere -= OnSettingsChangedElsewhere;
        _settingsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _settingsTimer.Tick += (_, _) =>
        {
            _settingsTimer.Stop();
            ReloadSharedFiles();
        };
        try
        {
            _settingsWatcher = new FileSystemWatcher(SettingsStore.Folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            foreach (var file in new[] { SettingsStore.FilePath, ThemeStore.FilePath, KeybindingsPath })
            {
                _settingsWatcher.Filters.Add(Path.GetFileName(file));
            }

            void Later(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
            {
                _settingsTimer.Stop();
                _settingsTimer.Start();
            });
            _settingsWatcher.Changed += Later;
            _settingsWatcher.Created += Later;
            _settingsWatcher.Renamed += Later;
            _settingsWatcher.Error += Later;
            _settingsWatcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Changes made elsewhere are seen when this window saves something.
        }
    }

    private void ReloadSharedFiles()
    {
        SettingsStore.Reload(_settings);

        // A change of this window that is not written yet stays: it is the later one.
        if (!_themeSaveTimer.IsEnabled && !_applyScheduled && ThemeStore.Load() is { } theme
            && !ThemeStore.Same(theme.Colors, theme.Modified, _themePanel.Colors, _themePanel.IsModified))
        {
            _themePanel.Show(theme.Colors, theme.Modified);
            ApplyTheme(save: false);
        }

        var keys = Keymap.LoadOverrides(KeybindingsPath);
        if (keys.Count != _keyOverrides.Count || keys.Any(k => !_keyOverrides.TryGetValue(k.Key, out var mine) || !mine.SequenceEqual(k.Value)))
        {
            _keyOverrides = keys;
            _keymap = null;
            _keysPage?.Refresh();
        }
    }

    private void OnSettingsChangedElsewhere(IReadOnlySet<string> names)
    {
        if (names.Contains(nameof(AppSettings.Breakpoints)))
        {
            _breakpoints.TakeOver(_settings.Breakpoints); // at once: the next change here saves the whole list
        }

        // The rest after the save it came with.
        Dispatcher.UIThread.Post(() =>
        {
            if (names.Contains(nameof(AppSettings.Editor)))
            {
                ApplyEditorSettings();
                _editorSettingsPage?.Refresh();
            }

            if (names.Contains(nameof(AppSettings.TrustedFolders)))
            {
                UpdateTrustIndicator();
                if (TrustTarget() is { } folder && _settings.IsTrusted(folder))
                {
                    CloseBanner(TrustBannerId, -1);
                }

                TrustChanged?.Invoke();
            }

            if (names.Contains(nameof(AppSettings.Proxy)))
            {
                IdeProxy.SetUser(_settings.Proxy);
            }

            if (names.Contains(nameof(AppSettings.DisabledPlugins)))
            {
                ApplyDisabledPlugins();
            }
        });
    }

    private void ApplyDisabledPlugins()
    {
        var changed = false;
        foreach (var plugin in _plugins.Plugins.Where(p => p.Error is null).ToList())
        {
            var on = !_settings.DisabledPlugins.Contains(plugin.Manifest.Id);
            if (on == plugin.IsActive)
            {
                continue;
            }

            changed = true;
            if (on)
            {
                _plugins.Activate(plugin, this);
            }
            else
            {
                _plugins.Deactivate(plugin);
            }
        }

        if (changed)
        {
            RebuildLanguages();
            ToolsChanged?.Invoke();
            _pluginsPage?.Refresh();
        }
    }

    /// <summary>
    /// Another window installed or removed plugins or programs: new plugins start here too. A new version of a plugin
    /// this window already runs waits for the restart.
    /// </summary>
    private void RefreshInstalled()
    {
        ApplyToolEnvironment();
        _toolchain = null;
        foreach (var gone in _plugins.Plugins.Where(p => p.IsUserInstalled && !Directory.Exists(p.Folder)).ToList())
        {
            _plugins.Deactivate(gone);
            _plugins.Remove(gone);
            if (_plugins.AddBuiltIn(gone.Manifest.Id) is { Error: null } builtIn && !_settings.DisabledPlugins.Contains(builtIn.Manifest.Id))
            {
                _plugins.Activate(builtIn, this);
            }
        }

        if (Directory.Exists(UserPluginsFolder))
        {
            foreach (var folder in Directory.EnumerateDirectories(UserPluginsFolder))
            {
                if (_plugins.Plugins.All(p => p.Manifest.Id != Path.GetFileName(folder)) && _plugins.AddFolder(folder, user: true) is { Error: null } added
                    && !_settings.DisabledPlugins.Contains(added.Manifest.Id))
                {
                    _plugins.Activate(added, this);
                }
            }
        }

        RebuildLanguages();
        ToolsChanged?.Invoke();
        _pluginsPage?.Refresh();
    }

    // ---------- Closing all windows ----------

    /// <summary>
    /// Closes every window, each after asking about its unsaved files; one "Cancel" keeps them all. The next start opens
    /// the same projects.
    /// </summary>
    /// <param name="last">Just before this window closes, as the last one.</param>
    private async Task CloseAllWindowsAsync(Action last)
    {
        if (_closingAll)
        {
            return;
        }

        _closingAll = true;
        var closing = false;
        try
        {
            if (!await ConfirmUnsavedAsync(UnsavedOnExit))
            {
                return;
            }

            IsEnabled = false; // no new edits while the others are asked
            StatusText.Text = L.T("windows.closing", "Closing all windows…");
            var others = WindowLink.Windows.Others();
            if (!await WindowLink.CloseOthersAsync(others, () => WindowLink.Windows.Remember(others.Select(w => w.Folder).Prepend(_tree.RootPath))))
            {
                StatusText.Text = L.T("windows.stay", "Another window stays open, so nothing was closed");
                return;
            }

            closing = true;
            last();
            _forceClose = true;
            Close();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = L.T("windows.closeFailed", "Could not close the windows: {0}", e.Message);
        }
        finally
        {
            if (!closing)
            {
                IsEnabled = true;
                _closingAll = false;
            }
        }
    }

    /// <summary>Another window closes all: this one asks about its files, then waits without taking edits.</summary>
    private async Task<bool> PrepareToCloseAsync()
    {
        if (_closingAll || _switchingProject)
        {
            return false;
        }

        _closingAll = true;
        if (_tabs.Any(t => t.IsDirty))
        {
            BringToFront();
            if (!await ConfirmUnsavedAsync(UnsavedOnExit))
            {
                _closingAll = false;
                return false;
            }
        }

        IsEnabled = false;
        return true;
    }

    private void FinishClosingAll(bool close)
    {
        if (close)
        {
            _forceClose = true;
            Close();
            return;
        }

        IsEnabled = true;
        _closingAll = false;
    }
}
