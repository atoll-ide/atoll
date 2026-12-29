using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using AvaloniaEdit.Document;
using Atoll.App.Common;
using Atoll.App.Editor;
using Atoll.App.Plugins;
using Atoll.App.UI;
using Atoll.Core.Editing;
using Atoll.Core.Files;
using Atoll.Core.Languages;
using Atoll.Languages;
using Atoll.Core.Settings;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Plugins: loading the enabled ones at startup, the "Плагины" page, and the API they use
/// (<see cref="IIdeHost"/>): side tabs, editor views and diffs, commands, events, open files.
/// </summary>
public partial class MainWindow : IIdeHost
{

    private PluginManager _plugins = null!;
    private PluginsPage? _pluginsPage;
    private long _pluginsStartMs;
    private LanguageRegistry _languages = LanguageRegistry.Empty;
    private LanguageConfigurations _languageConfigs = new(LanguageRegistry.Empty);
    private LanguageHost? _languageHost;
    private readonly ServerSettingsExtras _serverSettings = new();

    public event Action? RootFolderChanged;
    public event Action<string>? FileSaved;
    public event Action? WindowActivated;
    public event Action? FilesChangedOnDisk;
    public event Action? ProxyChanged;

    private void InitPlugins()
    {
        Activated += (_, _) => WindowActivated?.Invoke();
        Atoll.Core.Network.IdeProxy.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => ProxyChanged?.Invoke());

        var clock = Stopwatch.StartNew();
        _plugins = Startup.Plugins; // manifests were read before the window, for the UI language
        _plugins.ExtensionDataFolder = Path.Combine(SettingsStore.Folder, "extensions");
        _plugins.ExtensionStateChanged = () => _pluginsPage?.Refresh();
        foreach (var plugin in _plugins.Plugins)
        {
            if (plugin.Error is null && !_settings.DisabledPlugins.Contains(plugin.Manifest.Id))
            {
                _plugins.Activate(plugin, this);
            }
        }

        RebuildLanguages();
        _pluginsStartMs = clock.ElapsedMilliseconds + Startup.Milliseconds; // with reading manifests and the UI language
    }

    /// <summary>The plugins page (a section of "Настройки"), built on first use.</summary>
    private PluginsPage EnsurePluginsPage()
    {
        if (_pluginsPage is null)
        {
            _pluginsPage = new PluginsPage(new PluginsPageHost
            {
                Manager = () => _plugins,
                Catalog = BuildCatalogView,
                SetEnabled = SetPluginEnabled,
                Uninstall = plugin => _ = UninstallPluginAsync(plugin),
                InstallButton = CatalogButton,
                Details = LanguageServerDetails,
                Commands = plugin => plugin.CommandIds.Where(_commandsById.ContainsKey).Select(id => (_commandsById[id].Title, ShortcutOf(id))).ToList(),
                Screenshots = ScreenshotLoader,
                OpenScreenshots = OpenScreenshots,
                Restart = RestartIde,
                Actions = PluginsPageActions(),
            });
            if (_languageHost is { } host)
            {
                host.ServersChanged += () => _pluginsPage.Refresh();
            }
        }

        return _pluginsPage;
    }

    /// <summary>Turns a plugin on or off right away and remembers the choice.</summary>
    private void SetPluginEnabled(PluginInfo plugin, bool enabled)
    {
        var id = plugin.Manifest.Id;
        if (enabled)
        {
            _settings.DisabledPlugins.Remove(id);
            StatusText.Text = _plugins.Activate(plugin, this)
                ? L.T("plugins.enabled", "Plugin “{0}” enabled", plugin.Manifest.Name)
                : L.T("plugins.failedToStart", "Plugin “{0}” did not start: {1}", plugin.Manifest.Name, plugin.Error);
        }
        else
        {
            if (!_settings.DisabledPlugins.Contains(id))
            {
                _settings.DisabledPlugins.Add(id);
            }

            _plugins.Deactivate(plugin);
            StatusText.Text = L.T("plugins.disabled", "Plugin “{0}” disabled", plugin.Manifest.Name);
        }

        if (plugin.Manifest.Contributes is not null)
        {
            RebuildLanguages();
            if (enabled && plugin.IsActive && _languageHost is { } host)
            {
                _ = host.InstallMissingOfAsync(id);
            }

            // Tools are offered, not installed: the machine may already have them, and they can be big.
            if (enabled && plugin.IsActive)
            {
                _ = OfferMissingToolsAsync(id);
            }

            ToolsChanged?.Invoke(); // the plugin's tools appear on (or leave) the tools page
        }

        SettingsStore.Save(_settings);
        _pluginsPage?.Refresh();
    }

    // ---------- Languages ----------

    /// <summary>
    /// Collects the languages of the enabled plugins and hands them to the highlighting and the
    /// language engine; open tabs get their grammar and language name again.
    /// </summary>
    private void RebuildLanguages()
    {
        _languages = new LanguageRegistry(_plugins.Plugins
            .Where(p => p.IsActive && p.Manifest.Contributes is not null)
            .Select(p => new LanguagePack(p.Manifest.Id, p.Folder, p.Manifest.Contributes!)));
        ForEachGroup(() => _highlighter.SetLanguages(_languages));
        _languageConfigs = new LanguageConfigurations(_languages);

        // Installed tools whose plugin now sets other variables for them (same version): update, apply.
        var store = new Atoll.Core.Toolchain.ToolStore(Atoll.Core.Toolchain.ToolStore.DefaultFolder);
        if (_languages.Tools.Count(store.Refresh) > 0)
        {
            ApplyToolEnvironment();
        }

        if (_languageHost is null)
        {
            _languageHost = new LanguageHost(this, _languages, CompilerContextAsync, _serverSettings);
            // The first npm server brings the IDE's Node.js: terminals opened after that get node, npm, npx.
            _languageHost.ServersChanged += ApplyToolEnvironment;
            // Another default compiler, or one installed or removed: clangd restarts with its headers.
            ToolsChanged += () => _ = _languageHost?.CompilerMayHaveChangedAsync();
        }
        else
        {
            _languageHost.Update(_languages);
        }

        foreach (var tab in _tabs.Where(t => t.Kind == TabKind.File && t.FilePath is not null))
        {
            var (scope, name) = _highlighter.Detect(tab.FilePath!);
            tab.GrammarScope = tab.IsLarge ? null : scope;
            tab.LanguageName = name;
        }

        ForEachGroup(() =>
        {
            if (_active is { HasEditor: true } active)
            {
                _highlighter.Apply(active.GrammarScope);
                UpdateView();
                // The breakpoint column comes or goes with the language's debugger.
                ShowBreakpointsOf(_view, active is { Kind: TabKind.File, IsLarge: false } ? active.EditorDocument?.FilePath : null);
            }
        });

        EnsureDebugPanel();
        UpdateRunButton(); // of the focused half: the loop above ends on the last one
    }

    /// <summary>Typing rules and string/comment state at an offset of the active file, by the language there.</summary>
    private (LanguageConfiguration Config, ScopeContext Scope) TypingContextAt(int offset)
    {
        var fileLanguage = _active?.EditorDocument?.LanguageId ?? LanguageIds.PlainText;
        var scope = ScopeContext.FromScopes(_highlighter.ScopesAt(offset), fileLanguage);
        return (_languageConfigs.For(scope.Language), scope);
    }

    /// <summary>Under a language plugin on the plugins page: its server, installed or not, with a button.</summary>
    private Control? LanguageServerDetails(PluginInfo plugin)
    {
        if (_languageHost is not { } host || host.ServersOf(plugin.Manifest.Id) is not { Count: > 0 } servers)
        {
            return null;
        }

        var panel = new StackPanel { Spacing = 6, Margin = new Avalonia.Thickness(0, 4, 0, 0) };
        foreach (var server in servers)
        {
            var installed = host.IsInstalled(server);
            var text = new TextBlock
            {
                Text = installed
                    ? L.T("plugins.server.installed", "Language server: {0} — installed", server.PackageList)
                    : server.WhenFiles.Count > 0
                    ? L.T("plugins.server.onDemand", "Language server: {0} — offered in projects with {1}", server.PackageList, string.Join(", ", server.WhenFiles))
                    : L.T("plugins.server.missing", "Language server: {0} — not installed, no code intelligence", server.PackageList),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            };
            text.Classes.Add("caption");
            var button = new Button { Content = installed ? L.T("plugins.server.remove", "Remove Server") : L.T("plugins.server.install", "Install Server"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
            button.Classes.Add("small");
            var target = server;
            button.Click += (_, _) => _ = installed ? host.UninstallAsync(target) : host.InstallAsync(target);
            panel.Children.Add(new SideBySide(text, button, minMain: 200));
        }

        return panel;
    }

    // ---------- IIdeHost: basics ----------

    Window IIdeHost.Window => this;

    IDisposable IIdeHost.AddLanguageServerSettings(string serverId, System.Text.Json.Nodes.JsonObject settings) =>
        _serverSettings.Add(serverId, settings);

    string? IIdeHost.FindTool(string toolId) =>
        _languages.Tools.FirstOrDefault(t => string.Equals(t.Id, toolId, StringComparison.OrdinalIgnoreCase)) is { } definition
            ? _toolStore.FindAny(definition)?.Folder
            : null;

    async Task<string?> IIdeHost.EnsureToolAsync(string toolId, string? reason)
    {
        if (_languages.Tools.FirstOrDefault(t => string.Equals(t.Id, toolId, StringComparison.OrdinalIgnoreCase)) is not { } definition)
        {
            return null;
        }

        if (_toolStore.FindAny(definition) is { } installed)
        {
            return installed.Folder;
        }

        await InstallToolAsync(definition, askFirst: true, reason);
        return _toolStore.FindAny(definition)?.Folder;
    }

    IDisposable IIdeHost.UseProxy(Uri address) => Atoll.Core.Network.IdeProxy.Use(address);

    string? IIdeHost.RootFolder => _tree.RootPath;

    void IIdeHost.SetStatus(string text) => StatusText.Text = text;

    IEditorService IIdeHost.Editor => _editorService;

    // ---------- IIdeHost: commands ----------

    IDisposable IIdeHost.AddCommand(string title, KeyGesture? gesture, Action execute) =>
        // An older plugin without command ids: the title is unique enough within the palette.
        ((IIdeHost)this).AddCommand(title, title, gesture, execute);

    IDisposable IIdeHost.AddCommand(string id, string title, KeyGesture? gesture, Action execute)
    {
        var commandId = "plugin:" + id;
        _plugins.Activating?.CommandIds.Add(commandId);
        Command(commandId, title, gesture is null ? null : GestureText(gesture.Key, gesture.KeyModifiers), execute);
        return new ActionDisposable(() => RemoveCommand(commandId));
    }

    // ---------- IIdeHost: editor area ----------

    void IIdeHost.OpenView(string key, string title, Control content)
    {
        var tab = _tabs.FirstOrDefault(t => t.Kind == TabKind.View && t.ViewKey == key);
        if (tab is null)
        {
            tab = EditorTab.ForView(key, title, content);
            AddTab(tab);
        }

        Activate(tab);
    }

    bool IIdeHost.IsViewOpen(string key) => _tabs.Any(t => t.Kind == TabKind.View && t.ViewKey == key);

    void IIdeHost.CloseView(string key)
    {
        if (_tabs.FirstOrDefault(t => t.Kind == TabKind.View && t.ViewKey == key) is { } tab)
        {
            _ = CloseTabAsync(tab);
        }
    }

    void IIdeHost.OpenDiff(string key, string title, string sourcePath, string diffText)
    {
        var existing = _tabs.FirstOrDefault(t => t.DiffKey == key);
        if (existing?.Document is { } document)
        {
            if (document.Text != diffText)
            {
                document.Text = diffText;
                document.UndoStack.ClearAll();
            }

            Activate(existing);
            return;
        }

        var (scope, _) = _highlighter.Detect("changes.diff");
        var tab = EditorTab.ForDiff(title, key, sourcePath, new TextDocument(diffText), scope);
        AddTab(tab);
        Activate(tab);
    }

    // ---------- IIdeHost: open files ----------

    bool IIdeHost.HasUnsavedFiles => _tabs.Any(t => t.IsDirty);

    Task IIdeHost.SaveAllAsync() => SaveAllAsync();

    Task IIdeHost.ReloadOpenFilesFromDiskAsync() => ReloadOpenFilesFromDiskAsync();

    /// <summary>
    /// After switching branches or pulling, files on disk may have changed. Open tabs without
    /// unsaved edits are reloaded; tabs whose file no longer exists are left as they are.
    /// </summary>
    private async Task ReloadOpenFilesFromDiskAsync()
    {
        foreach (var tab in OnePerFile(_tabs.Where(t => t.Kind == TabKind.File && !t.IsDirty && t.FilePath is not null)).ToList())
        {
            if (!File.Exists(tab.FilePath) || tab.Document is null)
            {
                continue;
            }

            try
            {
                var path = tab.FilePath!;
                var (stamp, content) = await Task.Run(() => (Atoll.Core.Files.FileStamp.Of(path), TextFile.Read(path)));
                if (content.Text != tab.Document.Text)
                {
                    TakeDiskText(tab, content.Text);
                }

                RememberDiskStamp(path, stamp);
            }
            catch (Exception)
            {
                // Unreadable file: keep what is in the editor.
            }
        }
    }

    // ---------- IIdeHost: terminal ----------

    void IIdeHost.SetTerminalGitNames(ITerminalGitNames? provider) => _terminalGitNames = provider;

    ITerminalTab IIdeHost.OpenTerminal(TerminalRequest request) => OpenProgramTerminal(request);

    IDisposable IIdeHost.AddTerminalLauncher(string title, string? toolTip, Action open) => AddTerminalLauncher(title, toolTip, open);
}
