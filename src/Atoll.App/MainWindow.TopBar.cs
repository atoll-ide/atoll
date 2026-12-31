using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Atoll.App.Editor;
using Atoll.App.UI;
using Atoll.Core.Localization;
using Atoll.Core.Settings;
using Atoll.Sdk.UI;

namespace Atoll.App;

/// <summary>
/// The top bar: the project button (recent folders, open folder or file) and ⚙, which opens the
/// "Settings" tab with its sections. New features get a section or a palette command, not a button here.
/// </summary>
public partial class MainWindow
{
    private const string AppearanceSection = "appearance";
    private const string PluginsSection = "plugins";
    private const string ToolsSection = "tools";
    private const string EditorSection = "editor";
    private const string KeysSection = "keys";
    private const string AboutSection = "about";

    private void OpenLogsFolder()
    {
        var folder = Path.Combine(SettingsStore.Folder, "logs");
        Directory.CreateDirectory(folder);
        // By its full path, not by name (docs/SECURITY.md, S9).
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(explorer, $"\"{folder}\"") { UseShellExecute = false });
    }

    private KeysPage? _keysPage;

    private EditorSettingsPage? _editorSettingsPage;

    private SettingsView? _settingsView;

    private void InitTopBar()
    {
        SettingsButton.Content = IconView.Create(Icons.Settings, 17);
        Command("help.about", L.T("command.help.about", "About Atoll"), null, () => OpenSettings(AboutSection));
        Command("help.guide", L.T("command.help.guide", "Guide (in the Browser)"), null, () => OpenInBrowser(AboutPage.GuideUrl));
        Command("help.report", L.T("command.help.report", "Report a Problem…"), null, () => OpenSettings(AboutSection));
        Command("help.updates", L.T("command.help.updates", "Check for Updates"), null, () =>
        {
            OpenUpdates();
            _ = CheckForUpdatesAsync(TimeSpan.Zero, fromUser: true);
        });
    }

    // ---------- Project ----------

    private void OnProjectClick(object? sender, RoutedEventArgs e)
    {
        var current = _settings.LastFolder;
        var recent = _settings.RecentFolders
            .Where(p => !string.Equals(p, current, StringComparison.OrdinalIgnoreCase) && Directory.Exists(p))
            .ToList();
        ProjectMenu.Create(recent, _palette?.IsDark != false, path => _ = OpenProjectAsync(path), path => StartWindow(new Atoll.Core.Windows.WindowToStart(path)), path =>
        {
            _settings.RecentFolders.Remove(path);
            SaveSession();
        }, () => _ = PickFolderAsync(), () => _ = PickFileAsync(), () => StartWindow(new Atoll.Core.Windows.WindowToStart(null))).ShowAt(ProjectButton);
    }

    private static string FolderName(string path) => ProjectMenu.FolderName(path);

    // ---------- Settings ----------

    private void OnSettingsClick(object? sender, RoutedEventArgs e) => OpenSettings(_settingsView?.Current ?? AppearanceSection);

    private void OnAppearanceClick(object? sender, RoutedEventArgs e) => OpenSettings(AppearanceSection);

    private void OnPluginsClick(object? sender, RoutedEventArgs e) => OpenPluginsPage();

    private void OpenPluginsPage() => OpenSettings(PluginsSection);

    /// <summary>Puts the cursor into the search field of the open settings page; null when it has none.</summary>
    private Action? SettingsSearch => _active is not { Kind: TabKind.Settings } ? null : _settingsView?.Current switch
    {
        KeysSection when _keysPage is { } keys => keys.FocusSearch,
        PluginsSection when _pluginsPage is { } plugins => plugins.FocusSearch,
        ToolsSection when _toolsPage is { } tools => tools.FocusSearch,
        _ => null,
    };

    private void OpenToolsPage() => OpenSettings(ToolsSection);

    /// <summary>Opens (or switches to) the "Settings" tab on the given section.</summary>
    private void OpenSettings(string section)
    {
        _settingsView ??= new SettingsView(new[]
        {
            new SettingsSection(AppearanceSection, L.T("settings.appearance", "Appearance"), Icons.Appearance, AppearancePage),
            new SettingsSection(EditorSection, L.T("settings.editor", "Editor"), Icons.Editor, () => _editorSettingsPage ??= new EditorSettingsPage(EditorPrefs, () =>
            {
                ApplyEditorSettings();
                SaveEditorSettings();
            }, () => Task.Run(_history.SizeOnDisk), () =>
            {
                _history.Clear();
                return Task.Run(() => _history.Flush(TimeSpan.FromSeconds(30)));
            }, PruneHistory)),
            new SettingsSection(KeysSection, L.T("settings.keys", "Keyboard"), Icons.Keyboard, () => _keysPage ??= new KeysPage(
                () => CurrentKeymap, SaveKeymap, recording => _recordingShortcut = recording, GestureText, PluginOfCommand), () => _keysPage?.Refresh()),
            new SettingsSection(PluginsSection, L.T("settings.plugins", "Plugins"), Icons.Plugins, () => EnsurePluginsPage(), () =>
            {
                OnPluginsPageOpened();
                _pluginsPage!.Refresh();
            }),
            new SettingsSection(ToolsSection, L.T("settings.tools", "Tools"), Icons.Tools, () => EnsureToolsPage()),
            new SettingsSection(AboutSection, L.T("settings.about", "About"), Icons.Info, () => new AboutPage(AppVersion, _startedIn, () => _settings.CheckForUpdates,
                on =>
                {
                    _settings.CheckForUpdates = on;
                    SettingsStore.Save(_settings);
                },
                new UpdateRow(Updater, AppVersion, new UpdateActions(() => _ = CheckForUpdatesAsync(TimeSpan.Zero, fromUser: true),
                    () => _ = DownloadUpdateAsync(), InstallUpdate, OpenInBrowser)),
                OpenInBrowser,
                OpenLogsFolder)),
        });
        var tab = _tabs.FirstOrDefault(t => t.Kind == TabKind.Settings);
        if (tab is null)
        {
            tab = EditorTab.ForSettings(L.T("settings.title", "Settings"));
            AddTab(tab);
        }

        _settingsView.Show(section);
        Activate(tab);
    }
}
