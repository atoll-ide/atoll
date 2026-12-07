using Atoll.Core.Security;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Atoll.Core.Settings;
using Atoll.Sdk;
using SftpPlugin.Core;
using SftpPlugin.Transport;
using SftpPlugin.Views;
using Atoll.Core.Localization;

namespace SftpPlugin;

/// <summary>
/// Sync of the open folder with a server over SFTP or FTPS: the "Синхронизация" tab and palette commands.
/// Nothing is read or connected until the tab or a command is used; the SSH and FTP libraries load
/// on the first connection.
/// </summary>
public sealed class SyncPluginEntry : IIdePlugin
{
    private readonly List<IDisposable> _registrations = new();
    private IIdeHost? _host;
    private ISidePanel? _side;
    private SyncPanel? _panel;
    private SyncProfileStore? _store;
    private KnownHosts? _knownHosts;
    private SyncService? _service;
    private LoginFlow? _login;
    private SaveUploader? _uploader;

    internal IIdeHost Host => _host ?? throw new InvalidOperationException("The sync plugin is not active");

    /// <summary>The host, or null once the plugin is switched off (for work that finishes late).</summary>
    internal IIdeHost? HostOrNull => _host;

    internal LoginFlow Login => _login ??= new LoginFlow(this);

    /// <summary>%APPDATA%\Atoll\plugins\sftp: profiles, bases of past syncs, trusted servers.</summary>
    internal static string DataFolder => Path.Combine(SettingsStore.Folder, "plugins", "sftp");

    internal LayeredSecretStore Secrets { get; } = new(OperatingSystem.IsWindows() ? new WindowsSecretStore() : new MemorySecretStore());

    internal SyncProfileStore Store
    {
        get
        {
            if (_store is null)
            {
                _store = new SyncProfileStore(DataFolder);
                try
                {
                    _store.Load();
                }
                catch (Exception ex)
                {
                    Host.SetStatus(L.T("sftp.profilesUnreadable", "Sync: could not read profiles.json — {0}", ex.Message));
                }
            }

            return _store;
        }
    }

    internal KnownHosts KnownHosts => EnsureKnownHosts();

    internal SyncService Service => _service ??= new SyncService(Store, profile => RemoteConnectors.For(profile, KnownHosts, Secrets));

    internal KnownHosts EnsureKnownHosts() => _knownHosts ??= new KnownHosts(Path.Combine(DataFolder, "known-hosts.json"));

    internal IReadOnlyList<SyncProfile> ProfilesOfFolder() =>
        _host?.RootFolder is { } folder ? Store.ForFolder(folder).ToList() : [];

    public void Activate(IIdeHost host)
    {
        _host = host;
        _side = host.AddSidePanel(new SidePanelOptions
        {
            Id = "sftp", Title = L.T("sftp.panel.title", "Server"), ToolTip = L.T("sftp.panel.tip", "sync over SFTP / FTPS"), Icon = Atoll.Sdk.UI.Icons.Server, DefaultSide = SidePanelSide.Right,
            CreateContent = () => EnsurePanel(), Shown = () => EnsurePanel().Refresh(),
        });
        _registrations.Add(_side);

        _registrations.Add(host.AddCommand("sftp.compare", L.T("sftp.command.compare", "Sync: Compare with the Server"), null, () => Run(p => _ = p.CompareFromCommandAsync(SyncDirection.Both))));
        _registrations.Add(host.AddCommand("sftp.upload", L.T("sftp.command.upload", "Sync: Upload Changes to the Server"), null, () => Run(p => _ = p.CompareFromCommandAsync(SyncDirection.Upload))));
        _registrations.Add(host.AddCommand("sftp.download", L.T("sftp.command.download", "Sync: Download Changes from the Server"), null, () => Run(p => _ = p.CompareFromCommandAsync(SyncDirection.Download))));
        _registrations.Add(host.AddCommand("sftp.add", L.T("sftp.command.add", "Sync: Add Server…"), null, () => Run(p => _ = p.AddProfileFromCommandAsync())));

        host.RootFolderChanged += OnRootFolderChanged;
        host.FileSaved += OnFileSaved;
    }

    /// <summary>A profile was saved: a cancelled login no longer keeps its uploads on save off.</summary>
    internal void ProfileChanged(SyncProfile profile) => _uploader?.ProfileChanged(profile);

    private void OnFileSaved(string path)
    {
        // Nothing is read until there is a profile that wants uploads on save (profiles.json is small).
        if (Store.Profiles.Any(p => p.UploadOnSave))
        {
            (_uploader ??= new SaveUploader(this)).OnFileSaved(path);
        }
    }

    public void Deactivate()
    {
        if (_host is { } host)
        {
            host.RootFolderChanged -= OnRootFolderChanged;
            host.FileSaved -= OnFileSaved;
        }

        if (_uploader is { } uploader)
        {
            _ = uploader.DisposeAsync().AsTask();
            _uploader = null;
        }

        _panel?.CancelWork();
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _registrations.Clear();
        _panel = null;
        _side = null;
        _service = null;
        _login = null;
        _host = null;
    }

    private SyncPanel EnsurePanel() => _panel ??= new SyncPanel(this);

    private void Run(Action<SyncPanel> action)
    {
        _side?.Show();
        action(EnsurePanel());
    }

    private void OnRootFolderChanged()
    {
        if (_panel is { IsBusy: false } panel)
        {
            panel.Refresh();
        }
    }
}
