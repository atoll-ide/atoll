using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.App.Plugins;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>What the plugins page shows of the catalog: made by the window, which owns the downloads.</summary>
/// <param name="Restart">Installed updates that wait for a restart, or null.</param>
/// <param name="Note">Loading, an error, no catalog — or null.</param>
public sealed record CatalogView(Control? Restart, string? Note, IReadOnlyList<CatalogItem> Updates, IReadOnlyList<CatalogItem> Available);

/// <summary>A plugin of the catalog; <paramref name="Version"/> is "old → new" for an update.</summary>
public sealed record CatalogItem(string Id, string Name, string Version, string Description, Control Action);

/// <summary>A small button above the lists: refresh, the catalog's address…</summary>
public sealed record PluginsPageAction(string Title, string Tip, Action Click);

/// <summary>
/// The Plugins page: the installed plugins with a switch each (updates first) and, on the second tab, the
/// catalog; one filter for both. Turning a plugin on loads it right away; turning it off removes its tabs
/// and commands at once, and its code leaves memory at the next start.
/// </summary>
public sealed class PluginsPage : UserControl
{
    private readonly Func<PluginManager> _manager;
    private readonly Action<PluginInfo, bool> _setEnabled;
    private readonly Func<PluginInfo, Control?>? _details;
    private readonly Action<PluginInfo>? _uninstall;
    private readonly Func<CatalogView> _catalog;
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly TextBox _filter = new() { Classes = { "sideInput" }, PlaceholderText = L.T("pluginsPage.filter", "Find a plugin") };
    private readonly Button _installedTab = new() { Classes = { "segment" } };
    private readonly Button _catalogTab = new() { Classes = { "segment" } };
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private bool _showCatalog;

    /// <param name="details">Extra lines under a plugin (e.g. a language plugin's server with an install button), or null.</param>
    /// <param name="uninstall">Removes a plugin the user installed; null hides the buttons.</param>
    public PluginsPage(Func<PluginManager> manager, Action<PluginInfo, bool> setEnabled, Func<PluginInfo, Control?>? details,
        Action<PluginInfo>? uninstall, Func<CatalogView> catalog, IReadOnlyList<PluginsPageAction> actions)
    {
        _manager = manager;
        _setEnabled = setEnabled;
        _details = details;
        _uninstall = uninstall;
        _catalog = catalog;

        var content = new StackPanel { MaxWidth = 720, Margin = new Thickness(28, 22, 28, 28), Spacing = 12 };
        var intro = new StackPanel { Spacing = 6 };
        intro.Children.Add(new TextBlock { Text = L.T("pluginsPage.title", "Plugins"), FontWeight = FontWeight.SemiBold }.WithFontSize(UiFont.Title));
        intro.Children.Add(Caption(L.T("pluginsPage.intro.1", "Git, server sync, language support and the AI chat are separate plugins. ")
                                   + L.T("pluginsPage.intro.2", "A disabled plugin is not loaded at startup and takes no memory or time.")));
        content.Children.Add(intro);

        var buttons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        foreach (var action in actions)
        {
            var button = new Button { Content = action.Title, Classes = { "small" } };
            ToolTip.SetTip(button, action.Tip);
            button.Click += (_, _) => action.Click();
            buttons.Children.Add(button);
        }

        content.Children.Add(buttons);

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        tabs.Children.Add(_installedTab);
        tabs.Children.Add(_catalogTab);
        _installedTab.Click += (_, _) => ShowTab(catalog: false);
        _catalogTab.Click += (_, _) => ShowTab(catalog: true);
        _filter.TextChanged += (_, _) => Refresh();
        Avalonia.Automation.AutomationProperties.SetName(_filter, L.T("pluginsPage.filter", "Find a plugin"));
        content.Children.Add(new SideBySide(_filter, tabs, minMain: 160) { Gap = 8 });
        content.Children.Add(_list);

        Content = new ScrollViewer { Content = content };
    }

    private void ShowTab(bool catalog)
    {
        _showCatalog = catalog;
        Refresh();
    }

    /// <summary>Rebuilds the lists from the current state of the plugins and the catalog.</summary>
    public void Refresh()
    {
        _list.Children.Clear();
        var catalog = _catalog();
        var manager = _manager();
        _installedTab.Content = L.T("pluginsPage.tab.installed", "Installed · {0}", manager.Plugins.Count);
        _catalogTab.Content = L.T("pluginsPage.tab.catalog", "Catalog · {0}", catalog.Available.Count);
        _installedTab.Classes.Set("selected", !_showCatalog);
        _catalogTab.Classes.Set("selected", _showCatalog);

        if (catalog.Restart is { } restart)
        {
            _list.Children.Add(restart);
        }

        if (catalog.Note is { } note)
        {
            _list.Children.Add(Caption(note));
        }

        var before = _list.Children.Count;
        if (_showCatalog)
        {
            AddCatalogItems(catalog.Available);
            if (_list.Children.Count == before && (Filter.Length > 0 || catalog.Note is null))
            {
                _list.Children.Add(Caption(Filter.Length > 0
                    ? L.T("pluginsPage.nothingFound", "Nothing found")
                    : L.T("pluginsPage.catalogEmpty", "Everything in the catalog is already installed")));
            }

            return;
        }

        if (catalog.Updates.Any(Matches))
        {
            AddTitle(L.T("pluginsPage.group.updates", "Updates"), null);
            AddCatalogItems(catalog.Updates);
        }

        if (manager.Plugins.Count == 0)
        {
            _list.Children.Add(Caption(L.T("pluginsPage.noPlugins", "No plugins found. The IDE looks for them in {0}", manager.Folder)));
            return;
        }

        AddGroup(L.T("pluginsPage.group.features", "IDE Features"), null,
            Sorted(manager.Plugins.Where(p => !p.Manifest.IsLanguagePack && !p.Manifest.IsUiLanguagePack)));
        AddGroup(L.T("pluginsPage.group.languages", "Languages"),
            L.T("pluginsPage.languages.hint.1", "Each language is a separate plugin: highlighting, snippets, a language server (completion, errors). ")
            + L.T("pluginsPage.languages.hint.2", "Without the plugin, a file gets the built-in basic highlighting."),
            Sorted(manager.Plugins.Where(p => p.Manifest.IsLanguagePack)));
        AddGroup(L.T("pluginsPage.group.uiLanguages", "Interface Languages"),
            L.T("pluginsPage.uiLanguages.hint", "The language is chosen in Settings → Appearance and applies after a restart."),
            Sorted(manager.Plugins.Where(p => p.Manifest.IsUiLanguagePack)));
        if (_list.Children.Count == before)
        {
            _list.Children.Add(Caption(L.T("pluginsPage.nothingFound", "Nothing found")));
        }
    }

    private string Filter => _filter.Text?.Trim() ?? "";

    private bool Matches(CatalogItem item) => Matches(item.Id, item.Name, item.Description);

    private bool Matches(params string[] texts) =>
        Filter.Length == 0 || texts.Any(t => t.Contains(Filter, StringComparison.CurrentCultureIgnoreCase));

    private void AddCatalogItems(IEnumerable<CatalogItem> items)
    {
        foreach (var item in items.Where(Matches))
        {
            _list.Children.Add(PluginCard.Create("catalog:" + item.Id, item.Name, item.Version, item.Description, _expanded, item.Action));
        }
    }

    // By id, as the folders are read at start: a plugin installed by the user (found first) or just now
    // stays in the same place as the built-in one it replaces.
    private List<PluginInfo> Sorted(IEnumerable<PluginInfo> plugins) =>
        plugins.Where(p => Matches(p.Manifest.Id, p.Manifest.Name, p.Manifest.Description))
            .OrderBy(p => p.Manifest.Id, StringComparer.OrdinalIgnoreCase).ToList();

    private void AddTitle(string title, string? caption)
    {
        _list.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, _list.Children.Count == 0 ? 0 : 14, 0, 0),
        }.WithFontSize(UiFont.Large));
        if (caption is not null)
        {
            _list.Children.Add(Caption(caption));
        }
    }

    private void AddGroup(string title, string? caption, IReadOnlyList<PluginInfo> plugins)
    {
        if (plugins.Count == 0)
        {
            return;
        }

        AddTitle(title, caption);
        foreach (var plugin in plugins)
        {
            _list.Children.Add(BuildRow(plugin));
        }
    }

    private Control BuildRow(PluginInfo plugin)
    {
        var manifest = plugin.Manifest;
        var below = new StackPanel { Spacing = 4 };
        below.Children.Add(Caption(StateText(plugin)
            + (plugin.WaitingVersion is { } waiting ? L.T("pluginsPage.waiting", " · {0} is installed and starts working after a restart", waiting) : "")
            + (plugin.IsUserInstalled ? L.T("pluginsPage.userInstalled", " · installed by you") : "")));
        if (plugin.IsActive && _details?.Invoke(plugin) is { } details)
        {
            below.Children.Add(details);
        }

        var actions = new WrapPanel { ItemSpacing = 10 };
        if (plugin.IsUserInstalled && _uninstall is not null)
        {
            var remove = new Button { Content = L.T("pluginsPage.remove", "Remove"), Classes = { "flat", "small" }, VerticalAlignment = VerticalAlignment.Center };
            remove.Click += (_, _) => _uninstall(plugin);
            actions.Children.Add(remove);
        }

        var toggle = PluginCard.Switch(plugin.IsActive, manifest.Name);
        ToolTip.SetTip(toggle, plugin.IsActive ? L.T("pluginsPage.on", "Enabled") : L.T("pluginsPage.off", "Disabled"));
        toggle.IsEnabled = !plugin.IsBroken; // plugin.json could not be read: nothing to turn on
        toggle.IsCheckedChanged += (_, _) => _setEnabled(plugin, toggle.IsChecked == true);
        actions.Children.Add(toggle);

        return PluginCard.Create(manifest.Id, manifest.Name, manifest.Version, manifest.Description, _expanded, actions, below);
    }

    private static TextBlock Caption(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "caption" } };

    private static string StateText(PluginInfo plugin)
    {
        if (plugin.Error is { } error)
        {
            return L.T("pluginsPage.error", "Error: {0}", error);
        }

        if (plugin.IsActive && plugin.Instance is Atoll.App.Extensions.ProcessPlugin { Session: { } session })
        {
            return session.State switch
            {
                Atoll.Core.Extensions.ExtensionState.Running => session.ProcessId is { } pid ? L.T("pluginsPage.running.pid", "Running · separate process {0}", pid) : L.T("pluginsPage.running.process", "Running · separate process"),
                Atoll.Core.Extensions.ExtensionState.Starting => L.T("pluginsPage.starting", "Starting…"),
                Atoll.Core.Extensions.ExtensionState.Crashed => L.T("pluginsPage.crashed", "Stopped: error — {0}. It starts again when used", session.Error),
                Atoll.Core.Extensions.ExtensionState.Failed => L.T("pluginsPage.failed", "Not working: {0}", session.Error),
                _ => L.T("pluginsPage.processIdle", "Enabled · the process starts when used"),
            };
        }

        if (plugin.IsActive)
        {
            return L.T("pluginsPage.running", "Running");
        }

        return plugin.NeedsRestartToFreeMemory
            ? L.T("pluginsPage.offNeedsRestart", "Disabled. Memory is freed after the IDE restarts")
            : L.T("pluginsPage.offNotLoaded", "Disabled, not loaded");
    }
}
