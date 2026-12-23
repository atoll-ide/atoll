using System;
using System.Collections.Generic;
using System.IO;
using Atoll.Core.Localization;
using Atoll.Core.Security;
using Atoll.Core.Settings;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using Avalonia.Threading;
using XrayPlugin.Core;
using XrayPlugin.Views;

namespace XrayPlugin;

/// <summary>
/// A proxy for the IDE through Xray-core: the "Xray" panel with the user's servers, connect and disconnect.
/// Unless "connect when the IDE starts" is on, nothing runs until the user connects.
/// </summary>
public sealed class XrayPluginEntry : IIdePlugin
{
    private readonly List<IDisposable> _registrations = new();
    private IIdeHost? _host;
    private ISidePanel? _side;
    private XrayPanel? _panel;
    private Connection? _connection;
    private ProfileStore? _store;

    private static string DataFolder => Path.Combine(SettingsStore.Folder, "plugins", "xray");

    public void Activate(IIdeHost host)
    {
        _host = host;
        _store = new ProfileStore(DataFolder, OperatingSystem.IsWindows() ? new WindowsSecretStore() : new MemorySecretStore());
        try
        {
            _store.Load();
        }
        catch (Exception ex)
        {
            host.SetStatus(L.T("xray.notRead", "Xray: the servers were not read — {0}", ex.Message));
        }

        _connection = new Connection(host, _store);
        _side = host.AddSidePanel(new SidePanelOptions
        {
            Id = "xray", Title = "Xray", ToolTip = L.T("xray.panel.tip", "a proxy for the IDE"), Icon = Icons.Globe,
            DefaultSide = SidePanelSide.Right, CreateContent = () => _panel ??= new XrayPanel(host, _store, _connection),
        });
        _registrations.Add(_side);
        _registrations.Add(host.AddCommand("xray.connect", L.T("xray.command.connect", "Xray: Connect"), null, () =>
        {
            _side?.Show();
            if (_store?.Selected is { } profile)
            {
                _ = _connection?.ConnectAsync(profile);
            }
        }));
        _registrations.Add(host.AddCommand("xray.disconnect", L.T("xray.command.disconnect", "Xray: Disconnect"), null, () => _connection?.Disconnect()));

        if (_store is { ConnectOnStart: true, Selected: { } selected })
        {
            // After the window's own work, when the programs of the plugins are known.
            var connection = _connection;
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(connection, _connection))
                {
                    _ = connection.ConnectAsync(selected, atStart: true);
                }
            });
        }
    }

    public void Deactivate()
    {
        _connection?.Dispose();
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _registrations.Clear();
        (_connection, _panel, _side, _store, _host) = (null, null, null, null, null);
    }
}
