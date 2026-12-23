using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;
using Atoll.Core.Network;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using XrayPlugin.Core;

namespace XrayPlugin.Views;

/// <summary>The Xray panel: the state and one button on top, the servers, what goes through the proxy, the log.</summary>
internal sealed class XrayPanel : DockPanel
{
    private readonly IIdeHost _host;
    private readonly ProfileStore _store;
    private readonly Connection _connection;

    private readonly TextBlock _state = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap, Classes = { "caption" } };
    private readonly Button _main = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _check = new() { Classes = { "flat", "small" }, Content = L.T("xray.check", "Check") };
    private readonly Button _logButton = new() { Classes = { "flat", "small" }, Content = L.T("xray.log", "Log") };
    private readonly StackPanel _servers = new() { Spacing = 2 };
    private readonly CheckBox _onStart = new() { Content = L.T("xray.onStart", "Connect when the IDE starts") };
    private readonly TextBox _log = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 220, IsVisible = false,
        Classes = { "sideInput" }, FontFamily = new FontFamily("Cascadia Code,Consolas,Courier New"),
    };

    public XrayPanel(IIdeHost host, ProfileStore store, Connection connection)
    {
        (_host, _store, _connection) = (host, store, connection);
        Margin = new Thickness(8, 4, 8, 8);

        _main.Click += (_, _) => OnMain();
        _check.Click += (_, _) => _ = _connection.CheckAsync();
        _onStart.IsChecked = store.ConnectOnStart;
        _onStart.IsCheckedChanged += (_, _) =>
        {
            _store.ConnectOnStart = _onStart.IsChecked == true;
            Save();
        };

        var add = new Button { Classes = { "icon" }, Content = Icons.View(Icons.Plus, 16) };
        ToolTip.SetTip(add, L.T("xray.add.tip", "Add a server: a subscription, a link or a config"));
        Avalonia.Automation.AutomationProperties.SetName(add, L.T("xray.add.title", "Add a Server"));
        add.Click += (_, _) => _ = AddAsync();
        var serversHeader = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        SetDock(add, Dock.Right);
        serversHeader.Children.Add(add);
        serversHeader.Children.Add(new TextBlock { Classes = { "header" }, Text = L.T("xray.servers", "SERVERS"), VerticalAlignment = VerticalAlignment.Center });

        _logButton.Click += (_, _) =>
        {
            _log.IsVisible = !_log.IsVisible;
            _log.Text = _connection.Log;
        };

        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        links.Children.Add(_check);
        links.Children.Add(_logButton);

        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(_state);
        content.Children.Add(_details);
        content.Children.Add(_main);
        content.Children.Add(links);
        content.Children.Add(_log);
        content.Children.Add(serversHeader);
        content.Children.Add(_servers);
        content.Children.Add(_onStart);
        content.Children.Add(new TextBlock
        {
            Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
            Text = L.T("xray.scope", "Through Xray: the IDE's downloads, git over https, npm, the agents of the Agents panel (they restart by themselves, the conversation goes on) and terminals opened after connecting — open new ones in place of the old, with Claude Code too. Not through it: SSH and SFTP, Windows PowerShell's web commands, programs that ignore HTTP_PROXY, and the rest of the computer."),
        });
        Children.Add(new ScrollViewer { Content = content });

        _connection.Changed += Refresh;
        Refresh();
    }

    private void Refresh()
    {
        var name = _connection.Profile?.Name ?? "";
        _state.Text = _connection.State switch
        {
            ConnectionState.Connecting => L.T("xray.state.connecting", "Connecting: {0}…", name),
            ConnectionState.On => L.T("xray.state.on", "Connected: {0}", name),
            ConnectionState.Lost => L.T("xray.state.lost", "Connection lost: {0}", name),
            _ => L.T("xray.state.off", "Not connected"),
        };
        _details.Text = _connection.Details;
        _details.IsVisible = _connection.Details.Length > 0;
        // A problem is said in the text color, not the pale one of a caption.
        _details.Classes.Set("caption", !_connection.HasProblem);

        var off = _connection.State == ConnectionState.Off;
        _main.Content = off
            ? _store.Selected is null ? L.T("xray.add.button", "Add a Server…") : L.T("xray.connect", "Connect")
            : L.T("xray.disconnect", "Disconnect");
        _main.Classes.Set("primary", off);
        _check.IsVisible = _connection.State == ConnectionState.On;
        _logButton.IsVisible = _connection.Log.Length > 0;
        if (_log.IsVisible)
        {
            _log.Text = _connection.Log;
        }

        RefreshServers();
    }

    private void RefreshServers()
    {
        _servers.Children.Clear();
        var selected = _store.Selected?.Id;
        foreach (var profile in _store.Profiles.Where(p => p.SubscriptionId is null))
        {
            AddRow(profile);
        }

        foreach (var subscription in _store.Subscriptions)
        {
            _servers.Children.Add(SubscriptionHeader(subscription));
            foreach (var profile in _store.Profiles.Where(p => p.SubscriptionId == subscription.Id))
            {
                AddRow(profile);
            }
        }

        void AddRow(XrayProfile profile)
        {
            var row = new Button
            {
                Content = new TextBlock { Text = profile.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Classes = { "segment" },
                ContextMenu = profile.SubscriptionId is null ? Menu(profile) : null,
            };
            row.Classes.Set("selected", profile.Id == selected);
            ToolTip.SetTip(row, profile.SubscriptionId is null ? L.T("xray.server.tip", "{0}\nRight click: rename, remove", profile.Name) : profile.Name);
            row.Click += (_, _) => Select(profile);
            _servers.Children.Add(row);
        }

        if (_store.Unreadable.Count > 0)
        {
            _servers.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = L.T("xray.unreadable", "Cannot be decrypted, the key is no longer in Windows Credential Manager: {0}. Add them again.", string.Join(", ", _store.Unreadable)),
            });
            var forget = new Button { Classes = { "flat", "small" }, Content = L.T("xray.forget", "Remove Them") };
            forget.Click += (_, _) =>
            {
                _store.ForgetUnreadable();
                Save();
                Refresh();
            };
            _servers.Children.Add(forget);
        }
        else if (_store.Profiles.Count + _store.Subscriptions.Count == 0)
        {
            _servers.Children.Add(new TextBlock { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, Text = L.T("xray.empty", "No servers yet. Add the link or the subscription address your provider gave you.") });
        }
    }

    /// <summary>The provider's name with "refresh" and "remove" on the right.</summary>
    private Control SubscriptionHeader(XraySubscription subscription)
    {
        var refresh = new Button { Classes = { "icon" }, Content = Icons.View(Icons.Refresh, 14), IsEnabled = _refreshing is null };
        ToolTip.SetTip(refresh, L.T("xray.sub.refresh", "Get the servers of “{0}” again", subscription.Name));
        Avalonia.Automation.AutomationProperties.SetName(refresh, L.T("xray.sub.refresh", "Get the servers of “{0}” again", subscription.Name));
        refresh.Click += (_, _) => _ = RefreshSubscriptionAsync(subscription);
        var remove = new Button { Classes = { "icon" }, Content = Icons.View(Icons.Close, 14) };
        ToolTip.SetTip(remove, L.T("xray.sub.remove", "Remove the subscription “{0}”", subscription.Name));
        Avalonia.Automation.AutomationProperties.SetName(remove, L.T("xray.sub.remove", "Remove the subscription “{0}”", subscription.Name));
        remove.Click += (_, _) => _ = RemoveSubscriptionAsync(subscription);

        var header = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        SetDock(remove, Dock.Right);
        SetDock(refresh, Dock.Right);
        header.Children.Add(remove);
        header.Children.Add(refresh);
        header.Children.Add(new TextBlock { Text = subscription.Name, Classes = { "caption" }, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        return header;
    }

    private CancellationTokenSource? _refreshing;

    /// <summary>Reads the subscription again. The connection in use stays as it is until the user connects again.</summary>
    private async Task RefreshSubscriptionAsync(XraySubscription subscription)
    {
        if (_refreshing is not null)
        {
            return;
        }

        using var work = _refreshing = new CancellationTokenSource();
        RefreshServers();
        _host.SetStatus(L.T("xray.sub.reading", "Reading the subscription…"));
        try
        {
            using var http = new HttpClient(IdeProxy.CreateHandler());
            var content = await SubscriptionReader.FetchAsync(http, subscription.Url, work.Token);
            if (_store.Subscriptions.Any(s => s.Id == subscription.Id)) // not removed meanwhile
            {
                _store.SetSubscription(subscription with { Name = content.Title ?? subscription.Name }, content.Servers);
                Save();
                _host.SetStatus(Summary(content));
            }
        }
        catch (FormatException ex)
        {
            _host.SetStatus(L.T("xray.sub.failed", "Xray: the subscription was not refreshed — {0}", ex.Message));
        }
        finally
        {
            _refreshing = null;
            Refresh();
        }
    }

    private async Task RemoveSubscriptionAsync(XraySubscription subscription)
    {
        var answer = await new ConfirmDialog(L.T("xray.sub.remove.title", "Remove the Subscription"),
            L.T("xray.sub.remove.text", "Remove “{0}” with all its servers? They are deleted from this computer only.", subscription.Name),
            L.T("xray.remove", "Remove"), null).ShowDialog<ConfirmResult>(_host.Window);
        if (answer != ConfirmResult.Save)
        {
            return;
        }

        if (_connection.Profile?.SubscriptionId == subscription.Id)
        {
            _connection.Disconnect();
        }

        _store.RemoveSubscription(subscription.Id);
        Save();
        Refresh();
    }

    private static string Summary(SubscriptionContent content) =>
        L.Plural("xray.sub.added", content.Servers.Count, "Xray: {0} server", "Xray: {0} servers")
        + (content.Skipped > 0 ? L.T("xray.sub.skipped", " · not supported and skipped: {0}", content.Skipped) : "");

    private ContextMenu Menu(XrayProfile profile)
    {
        var rename = new MenuItem { Header = L.T("xray.rename", "Rename…") };
        rename.Click += (_, _) => _ = RenameAsync(profile);
        var remove = new MenuItem { Header = L.T("xray.remove", "Remove") };
        remove.Click += (_, _) => _ = RemoveAsync(profile);
        return new ContextMenu { ItemsSource = new[] { rename, remove } };
    }

    private void OnMain()
    {
        if (_connection.State != ConnectionState.Off)
        {
            _connection.Disconnect();
        }
        else if (_store.Selected is { } profile)
        {
            _ = _connection.ConnectAsync(profile);
        }
        else
        {
            _ = AddAsync();
        }
    }

    /// <summary>Chooses a server; while connected, moves the connection to it.</summary>
    private void Select(XrayProfile profile)
    {
        _store.SelectedId = profile.Id;
        Save();
        if (_connection.State != ConnectionState.Off && _connection.Profile?.Id != profile.Id)
        {
            _ = _connection.ConnectAsync(profile);
        }
        else
        {
            RefreshServers();
        }
    }

    private async Task AddAsync()
    {
        if (await new AddDialog().ShowDialog<Added?>(_host.Window) is not { } added)
        {
            return;
        }

        if (added.Subscription is { } subscription)
        {
            _store.SetSubscription(subscription, added.Content.Servers);
        }
        else
        {
            _store.Add(added.Content.Servers);
        }

        if (_connection.State == ConnectionState.Off)
        {
            _store.SelectedId = added.Content.Servers[0].Id;
        }

        _host.SetStatus(Summary(added.Content));
        Save();
        Refresh();
    }

    private async Task RenameAsync(XrayProfile profile)
    {
        if (await new InputDialog(L.T("xray.rename.title", "Rename the Server"), L.T("xray.rename.label", "Name:"), profile.Name).ShowDialog<string?>(_host.Window) is { } name)
        {
            _store.Rename(profile.Id, name);
            Save();
            RefreshServers();
        }
    }

    private async Task RemoveAsync(XrayProfile profile)
    {
        var answer = await new ConfirmDialog(L.T("xray.remove.title", "Remove the Server"),
            L.T("xray.remove.text", "Remove “{0}”? Its link or config is deleted from this computer.", profile.Name),
            L.T("xray.remove", "Remove"), null).ShowDialog<ConfirmResult>(_host.Window);
        if (answer != ConfirmResult.Save)
        {
            return;
        }

        if (_connection.Profile?.Id == profile.Id)
        {
            _connection.Disconnect();
        }

        _store.Remove(profile.Id);
        Save();
        Refresh();
    }

    private void Save()
    {
        try
        {
            _store.Save();
        }
        catch (Exception ex)
        {
            _host.SetStatus(L.T("xray.notSaved", "Xray: the servers were not saved — {0}", ex.Message));
        }
    }
}
