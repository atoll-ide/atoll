using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Threading;
using Atoll.Core.Extensions;
using Atoll.Core.Rpc;
using Atoll.Core.Plugins;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using Atoll.Core.Localization;

namespace Atoll.App.Extensions;

/// <summary>
/// An extension that is a separate program (plugin.json with "process"), seen by the IDE as an ordinary
/// plugin: turning it on adds its commands and tabs from the manifest without starting anything; the
/// process starts when one of them is used (or by "activation"), and is stopped when idle or turned off.
/// The extension's requests (dialogs, opening files, tab contents) are carried out on the UI thread.
/// </summary>
public sealed class ProcessPlugin : IIdePlugin, IExtensionHostSide
{
    private static readonly TimeSpan IdleCheckInterval = TimeSpan.FromMinutes(1);

    private readonly PluginManifest _manifest;
    private readonly string _folder;
    private readonly string _dataFolder;
    private readonly Action _stateChanged;
    private readonly List<IDisposable> _registrations = new();
    private readonly Dictionary<string, ExtensionView> _views = new();
    private readonly List<(string ViewId, ISidePanel Panel)> _sidePanels = new();
    private IIdeHost? _host;
    private ExtensionSession? _session;
    private DispatcherTimer? _idleTimer;

    // Read by the session on a background thread: kept up to date on the UI thread.
    private volatile string? _rootFolder;
    private volatile string? _activeFile;
    private volatile bool _dark = true;

    public ProcessPlugin(PluginManifest manifest, string folder, string dataFolder, Action stateChanged)
    {
        _manifest = manifest;
        _folder = folder;
        _dataFolder = dataFolder;
        _stateChanged = stateChanged;
    }

    /// <summary>For the plugins page: state of the process, null when it was never started.</summary>
    public ExtensionSession? Session => _session;

    public void Activate(IIdeHost host)
    {
        _host = host;
        _rootFolder = host.RootFolder;
        _activeFile = host.Editor.Active?.FilePath;
        _dark = host.IsDarkTheme;
        _session = new ExtensionSession(new ExtensionStart(_manifest.Id, _manifest.Version, _folder, _manifest.Process!, _dataFolder), this);
        _session.StateChanged += () => Dispatcher.UIThread.Post(OnSessionStateChanged);

        var contributes = _manifest.Contributes;
        foreach (var command in contributes?.Commands ?? new())
        {
            var id = command.Id;
            _registrations.Add(host.AddCommand(id, command.Title, ParseKey(command.Key), () => _ = RunCommandAsync(id)));
        }

        foreach (var view in contributes?.Views ?? new())
        {
            var viewId = view.Id;
            if (view.Location == ViewLocations.Editor)
            {
                _registrations.Add(host.AddCommand("view." + viewId, view.Title, null, () => OpenEditorView(viewId, view.Title)));
            }
            else
            {
                var panel = host.AddSidePanel(new SidePanelOptions
                {
                    Id = $"{_manifest.Id}:{viewId}", Title = view.Title, ToolTip = view.ToolTip, Icon = view.Icon,
                    CreateContent = () => View(viewId), Shown = () => _ = View(viewId).OpenAsync(),
                });
                _sidePanels.Add((viewId, panel));
                _registrations.Add(panel);
            }
        }

        host.FileSaved += OnFileSaved;
        host.RootFolderChanged += OnRootFolderChanged;
        host.ThemeChanged += OnThemeChanged;
        host.Editor.ActiveChanged += OnActiveChanged;
        host.Editor.DocumentOpened += OnDocumentOpened;

        _idleTimer = new DispatcherTimer { Interval = IdleCheckInterval };
        _idleTimer.Tick += (_, _) => CheckIdle();
        _idleTimer.Start();

        if (_manifest.Activation.Contains(ActivationEvents.OnStartup))
        {
            _ = StartAsync();
        }
        else if (host.Editor.OpenDocuments.Any(d => WantsLanguage(d.LanguageId)))
        {
            _ = StartAsync();
        }
    }

    public void Deactivate()
    {
        if (_host is { } host)
        {
            host.FileSaved -= OnFileSaved;
            host.RootFolderChanged -= OnRootFolderChanged;
            host.ThemeChanged -= OnThemeChanged;
            host.Editor.ActiveChanged -= OnActiveChanged;
            host.Editor.DocumentOpened -= OnDocumentOpened;
            foreach (var key in _views.Keys.Select(EditorViewKey).Where(host.IsViewOpen).ToList())
            {
                host.CloseView(key);
            }
        }

        _idleTimer?.Stop();
        _idleTimer = null;
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _registrations.Clear();
        _sidePanels.Clear();
        _views.Clear();
        _session?.Dispose(); // ends the process now: an update or removal can replace its files
        _session = null;
        _host = null;
    }

    private async Task StartAsync()
    {
        if (_session is not { } session)
        {
            return;
        }

        try
        {
            await session.EnsureStartedAsync();
        }
        catch (RpcException ex)
        {
            SetStatus(L.T("extension.startFailed", "“{0}” did not start: {1}", _manifest.Name, FirstLine(ex.Message)));
        }
    }

    private async Task RunCommandAsync(string command)
    {
        if (_session is not { } session)
        {
            return;
        }

        try
        {
            await session.ExecuteCommandAsync(command);
        }
        catch (RpcException ex)
        {
            SetStatus($"«{_manifest.Name}»: {FirstLine(ex.Message)}");
        }
    }

    private ExtensionView View(string viewId)
    {
        if (!_views.TryGetValue(viewId, out var view))
        {
            view = new ExtensionView(viewId, () => _session, SetStatus);
            _views[viewId] = view;
        }

        return view;
    }

    private string EditorViewKey(string viewId) => $"ext:{_manifest.Id}:{viewId}";

    private void OpenEditorView(string viewId, string title)
    {
        if (_host is not { } host)
        {
            return;
        }

        var view = View(viewId);
        host.OpenView(EditorViewKey(viewId), title, view);
        _ = view.OpenAsync();
    }

    /// <summary>Every minute: tabs that were closed or hidden are told to the extension, then the idle check.</summary>
    private void CheckIdle()
    {
        if (_session is not { } session || _host is not { } host)
        {
            return;
        }

        foreach (var (viewId, view) in _views)
        {
            var visible = _sidePanels.Any(s => s.ViewId == viewId && s.Panel.IsVisible) || host.IsViewOpen(EditorViewKey(viewId));
            if (!visible && view.IsOpen)
            {
                view.MarkClosed();
                session.CloseView(viewId);
            }
        }

        session.CheckIdle(DateTime.UtcNow);
    }

    /// <summary>
    /// The process ended (crash, idle, turned off): the new one knows nothing about open tabs, so they are
    /// asked for again when shown; one that is on screen says so and offers to start it again.
    /// </summary>
    private void OnSessionStateChanged()
    {
        if (_session is { State: ExtensionState.Crashed or ExtensionState.Failed or ExtensionState.Idle } session)
        {
            foreach (var (viewId, view) in _views)
            {
                var visible = _sidePanels.Any(s => s.ViewId == viewId && s.Panel.IsVisible) || (_host?.IsViewOpen(EditorViewKey(viewId)) ?? false);
                view.Stopped(visible && session.State != ExtensionState.Idle ? session.Error : null);
            }
        }

        _stateChanged();
    }

    private bool WantsLanguage(string languageId) =>
        _manifest.Activation.Any(a => ActivationEvents.Language(a) is { } id && string.Equals(id, languageId, StringComparison.OrdinalIgnoreCase));

    private void OnDocumentOpened(IEditorDocument document)
    {
        if (WantsLanguage(document.LanguageId) && _session is { State: not ExtensionState.Running and not ExtensionState.Starting })
        {
            _ = StartAsync();
        }
    }

    private void OnFileSaved(string path) => _session?.NotifyEvent("file/saved", new { path });

    private void OnRootFolderChanged()
    {
        _rootFolder = _host?.RootFolder;
        _session?.NotifyEvent("workspace/folderChanged", new { rootFolder = _rootFolder });
    }

    private void OnThemeChanged()
    {
        _dark = _host?.IsDarkTheme ?? true;
        _session?.NotifyEvent("window/themeChanged", new { theme = _dark ? "dark" : "light" });
    }

    private void OnActiveChanged()
    {
        _activeFile = _host?.Editor.Active?.FilePath;
        _session?.NotifyEvent("editor/activeFileChanged", new { path = _activeFile });
    }

    private static KeyGesture? ParseKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        try
        {
            return KeyGesture.Parse(key);
        }
        catch (Exception)
        {
            return null; // a key the IDE does not understand: the command is still in the palette
        }
    }

    private static string FirstLine(string text) => text.Split('\n')[0];

    // ---------- IExtensionHostSide (background thread → UI thread) ----------

    string? IExtensionHostSide.RootFolder => _rootFolder;

    bool IExtensionHostSide.IsDarkTheme => _dark;

    string? IExtensionHostSide.ActiveFile => _activeFile;

    public void SetStatus(string text) => Dispatcher.UIThread.Post(() => _host?.SetStatus(text));

    Task<string?> IExtensionHostSide.ShowMessageAsync(string kind, string text, IReadOnlyList<string> buttons) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (_host is not { } host)
            {
                return null;
            }

            if (buttons.Count == 0 && kind is not ("error" or "warning"))
            {
                host.SetStatus(text); // a plain notice does not need a window
                return null;
            }

            var title = kind == "error" ? L.T("extension.errorTitle", "{0}: error", _manifest.Name) : _manifest.Name;
            if (buttons.Count == 0)
            {
                await new MessageDialog(title, text).ShowDialog(host.Window);
                return null;
            }

            return await new ChoiceDialog(title, text, buttons).ShowDialog<string?>(host.Window);
        });

    Task<string?> IExtensionHostSide.AskInputAsync(string title, string prompt, string value) =>
        Dispatcher.UIThread.InvokeAsync(async () => _host is { } host
            ? await new InputDialog(title.Length > 0 ? title : _manifest.Name, prompt, value) { AllowEmpty = true }.ShowDialog<string?>(host.Window)
            : null);

    Task IExtensionHostSide.OpenFileAsync(string path, int line, int character) =>
        Dispatcher.UIThread.InvokeAsync(() => _host?.OpenFileAtAsync(path, line, character) ?? Task.CompletedTask);

    void IExtensionHostSide.OpenDiff(string title, string path, string diff) =>
        Dispatcher.UIThread.Post(() => _host?.OpenDiff($"ext:{_manifest.Id}:diff:{path}", title, path, diff));

    void IExtensionHostSide.UpdateView(string viewId, JsonElement content) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_views.TryGetValue(viewId, out var view))
            {
                view.Show(content);
            }
        });

    void IExtensionHostSide.Log(string extensionId, string text) => ExtensionLog.Write(extensionId, text);
}

/// <summary>Messages extensions write with "log": %APPDATA%\Atoll\logs\extensions.log, at most ~1 MB.</summary>
internal static class ExtensionLog
{
    private const long MaxBytes = 1 << 20;
    private static readonly object Lock = new();

    public static void Write(string extensionId, string text)
    {
        var folder = Path.Combine(Atoll.Core.Settings.SettingsStore.Folder, "logs");
        var path = Path.Combine(folder, "extensions.log");
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(folder);
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                {
                    File.Move(path, path + ".old", overwrite: true);
                }

                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{extensionId}] {text}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a log is not worth an error
            }
        }
    }
}
