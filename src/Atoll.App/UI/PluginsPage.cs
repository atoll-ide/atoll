using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.App.Plugins;
using Atoll.Core.Editing;
using Atoll.Core.Localization;
using Atoll.Core.Plugins;
using Atoll.Sdk;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>What the plugins page shows of the catalog: made by the window, which owns the downloads.</summary>
/// <param name="Restart">Installed updates that wait for a restart, or null.</param>
/// <param name="Note">Loading, an error, no catalog — or null.</param>
public sealed record CatalogView(Control? Restart, string? Note, IReadOnlyList<CatalogEntry> Entries);

/// <summary>A small button above the lists: refresh, the catalog's address…</summary>
public sealed record PluginsPageAction(string Title, string Tip, Action Click);

/// <summary>What the plugins page asks the window to do or to make.</summary>
public sealed record PluginsPageHost
{
    public required Func<PluginManager> Manager { get; init; }

    public required Func<CatalogView> Catalog { get; init; }

    public required Action<PluginInfo, bool> SetEnabled { get; init; }

    /// <summary>Removes a plugin the user installed.</summary>
    public required Action<PluginInfo> Uninstall { get; init; }

    /// <summary>The install or update button of a catalog plugin (installed version or null); the last one: with the download size.</summary>
    public required Func<CatalogEntry, string?, bool, Button> InstallButton { get; init; }

    /// <summary>More about a plugin that is on (a language plugin's server with an install button), or null.</summary>
    public required Func<PluginInfo, Control?> Details { get; init; }

    /// <summary>The palette commands of a plugin that is on, with their shortcuts.</summary>
    public required Func<PluginInfo, IReadOnlyList<(string Title, string? Shortcut)>> Commands { get; init; }

    public required ScreenshotLoader Screenshots { get; init; }

    /// <summary>Shows a plugin's screenshots large, starting with the given one.</summary>
    public required Action<CatalogEntry, int> OpenScreenshots { get; init; }

    public required Action Restart { get; init; }

    public required IReadOnlyList<PluginsPageAction> Actions { get; init; }
}

/// <summary>
/// The Plugins page: the list on the left (installed, catalog, updates), the chosen plugin on the right with its
/// README. Turning a plugin on loads it right away; turning it off removes its tabs and commands at once, and its
/// code leaves memory at the next start.
/// </summary>
public sealed class PluginsPage : UserControl
{
    /// <summary>A plugin of the page: installed, in the catalog, or both.</summary>
    private sealed record Row(PluginListItem Item, PluginInfo? Plugin, CatalogEntry? Entry);

    private readonly PluginsPageHost _host;
    private readonly ListDetailsView _view;
    private readonly StackPanel _notes = new() { Spacing = 8, Margin = new Thickness(SettingsParts.Side, 0, SettingsParts.Side, 12) };
    private readonly Button _stateButton = new() { Classes = { "flat", "small" }, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly Dictionary<PluginListTab, Button> _tabs = new();

    private Dictionary<string, Row> _rows = new(StringComparer.Ordinal);
    private PluginListTab _tab = PluginListTab.Installed;
    private PluginListState _state = PluginListState.All;

    public PluginsPage(PluginsPageHost host)
    {
        _host = host;
        _stateButton.Click += (_, _) => ChooseState();
        _view = new ListDetailsView(DetailsOf, L.T("pluginsPage.filter", "Find a plugin"), L.T("pluginsPage.back", "All Plugins"), _stateButton);
        _view.SearchChanged += Refresh;

        var buttons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        foreach (var action in host.Actions)
        {
            var button = new Button { Content = action.Title, Classes = { "small" } };
            ToolTip.SetTip(button, action.Tip);
            button.Click += (_, _) => action.Click();
            buttons.Children.Add(button);
        }

        _view.Header.Children.Add(SettingsParts.Head(L.T("settings.plugins", "Plugins"),
            L.T("pluginsPage.intro", "Only what you need: a plugin that is turned off is not loaded at all."), buttons));

        var tabs = new WrapPanel { ItemSpacing = 4, LineSpacing = 4, Margin = new Thickness(SettingsParts.Side, 0, SettingsParts.Side, 12) };
        foreach (var tab in Enum.GetValues<PluginListTab>())
        {
            var button = new Button { Classes = { "segment" } };
            button.Click += (_, _) => ShowTab(tab);
            _tabs[tab] = button;
            tabs.Children.Add(button);
        }

        _view.Header.Children.Add(tabs);
        _view.Header.Children.Add(_notes);
        Content = _view;
    }

    /// <summary>Puts the cursor into the search field (Ctrl+F).</summary>
    public void FocusSearch() => _view.FocusSearch();

    /// <summary>Shows the current state of the plugins and the catalog; the choice, the scrolling and the focus stay.</summary>
    public void Refresh()
    {
        var catalog = _host.Catalog();
        _rows = Rows(catalog);

        _notes.Children.Clear();
        if (catalog.Restart is { } restart)
        {
            _notes.Children.Add(restart);
        }

        if (catalog.Note is { } note)
        {
            _notes.Children.Add(Details.Caption(note));
        }

        _notes.IsVisible = _notes.Children.Count > 0;

        foreach (var (tab, button) in _tabs)
        {
            var count = PluginList.Count(_rows.Values.Select(r => r.Item), tab);
            button.Content = tab switch
            {
                PluginListTab.Installed => L.T("pluginsPage.tab.installed", "Installed · {0}", count),
                PluginListTab.Catalog => L.T("pluginsPage.tab.catalog", "Catalog · {0}", count),
                _ => L.T("pluginsPage.tab.updates", "Updates · {0}", count),
            };
            button.Classes.Set("selected", tab == _tab);
        }

        _stateButton.IsVisible = _tab == PluginListTab.Installed;
        _stateButton.Content = StateContent();
        AutomationProperties.SetName(_stateButton, L.T("pluginsPage.state.tip", "Show: {0}", StateName(_state)));

        var groups = PluginList.Build(_rows.Values.Select(r => r.Item), _tab, _state, _view.SearchText)
            .Select(g => new ListRowGroup(g.Group.ToString(), GroupName(g.Group), g.Items.Select(i => ListRowOf(_rows[i.Id])).ToList()))
            .ToList();
        _view.Show(groups, EmptyText(catalog.Note is not null), _rows.ContainsKey);
    }

    // ---------- What there is ----------

    private Dictionary<string, Row> Rows(CatalogView catalog)
    {
        var rows = new Dictionary<string, Row>(StringComparer.Ordinal);
        var entries = catalog.Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        foreach (var plugin in _host.Manager().Plugins)
        {
            var manifest = plugin.Manifest;
            // A folder whose plugin.json could not be read may have the name of another plugin.
            var id = plugin.IsBroken ? "broken:" + plugin.Folder : manifest.Id;
            var entry = plugin.IsBroken ? null : entries.GetValueOrDefault(manifest.Id);
            var hasUpdate = entry is not null && PluginCatalog.CompareVersions(entry.Version, plugin.WaitingVersion ?? manifest.Version) > 0;
            var group = manifest.IsLanguagePack ? PluginGroup.Languages : manifest.IsUiLanguagePack ? PluginGroup.UiLanguages : PluginGroup.Features;
            // An installed version from before summaries: the catalog has one.
            var summary = PluginList.SummaryOf(manifest.Summary.Length > 0 ? manifest.Summary : entry?.Summary ?? "", manifest.Description);
            rows[id] = new Row(new PluginListItem(id, manifest.Name, summary, manifest.Description, group, true, plugin.IsActive, hasUpdate), plugin, entry);
        }

        foreach (var entry in catalog.Entries.Where(e => !rows.ContainsKey(e.Id)))
        {
            var group = entry.IsLanguage ? PluginGroup.Languages : entry.IsUiLanguage ? PluginGroup.UiLanguages : PluginGroup.Features;
            rows[entry.Id] = new Row(new PluginListItem(entry.Id, entry.Name, PluginList.SummaryOf(entry.Summary, entry.Description), entry.Description,
                group, false, false, false), null, entry);
        }

        return rows;
    }

    private static string IconOf(Row row) => row.Plugin?.Manifest.Icon is { Length: > 0 } own ? own : row.Entry?.Icon ?? "";

    private static bool NeedsNewerIde(CatalogEntry entry) => entry.ApiVersion > IdeApi.Version;

    // ---------- The list ----------

    private void ShowTab(PluginListTab tab)
    {
        _tab = tab;
        _view.Restart();
        Refresh();
    }

    private static string GroupName(PluginGroup group) => group switch
    {
        PluginGroup.Features => L.T("pluginsPage.group.features", "IDE Features"),
        PluginGroup.Languages => L.T("pluginsPage.group.languages", "Languages"),
        _ => L.T("pluginsPage.group.uiLanguages", "Interface Languages"),
    };

    /// <summary>Why the list is empty; null when a note above it says that already.</summary>
    private string? EmptyText(bool hasNote)
    {
        if (_view.SearchText.Length > 0 || (_tab == PluginListTab.Installed && _state != PluginListState.All))
        {
            return L.T("pluginsPage.nothingFound", "Nothing found");
        }

        return _tab switch
        {
            PluginListTab.Installed => L.T("pluginsPage.noPlugins", "No plugins found. The IDE looks for them in {0}", _host.Manager().Folder),
            _ when hasNote => null,
            PluginListTab.Updates => L.T("pluginsPage.upToDate", "All plugins are up to date"),
            _ => L.T("pluginsPage.catalogEmpty", "Everything in the catalog is already installed"),
        };
    }

    private ListRow ListRowOf(Row row)
    {
        var (notice, isError) = Problem(row);
        return new ListRow(row.Item.Id, IconOf(row), row.Item.Name, row.Item.Summary)
        {
            Notice = notice,
            IsError = isError,
            IsDimmed = row.Plugin is { IsActive: false },
            Action = HasRowAction(row) ? () => RowAction(row) : null,
        };
    }

    /// <summary>What must not wait until the plugin is opened: it does not work, or not yet.</summary>
    private (string? Text, bool IsError) Problem(Row row)
    {
        if (row.Plugin is not { } plugin)
        {
            return (row.Entry is { } entry && NeedsNewerIde(entry) ? L.T("catalog.needsNewerIde", "Needs a Newer IDE") : null, false);
        }

        if (plugin.Error is not null
            || plugin is { IsActive: true, Instance: Extensions.ProcessPlugin { Session.State: Core.Extensions.ExtensionState.Crashed or Core.Extensions.ExtensionState.Failed } })
        {
            return (StateText(plugin), true);
        }

        if (plugin.WaitingVersion is { } waiting)
        {
            return (L.T("pluginsPage.row.waiting", "Version {0} works after a restart", waiting), false);
        }

        return row.Item.HasUpdate
            ? (L.T("pluginsPage.row.update", "Update: {0} → {1}", plugin.Manifest.Version, row.Entry!.Version), false)
            : (null, false);
    }

    private bool HasRowAction(Row row) =>
        (row.Plugin is not null && _tab != PluginListTab.Updates) || (row.Entry is { } entry && !NeedsNewerIde(entry));

    private Control RowAction(Row row)
    {
        if (row.Plugin is { } plugin && _tab != PluginListTab.Updates)
        {
            var toggle = Toggle(plugin);
            toggle.Margin = new Thickness(6, -4, -4, -4); // air at the row's edge
            return toggle;
        }

        var button = _host.InstallButton(row.Entry!, row.Plugin?.Manifest.Version, false);
        button.Margin = new Thickness(6, 0, 8, 0);
        return button;
    }

    private ToggleSwitch Toggle(PluginInfo plugin)
    {
        var toggle = IdeSwitch.Create(plugin.IsActive, plugin.Manifest.Name);
        ToolTip.SetTip(toggle, plugin.IsActive ? L.T("pluginsPage.on", "Enabled") : L.T("pluginsPage.off", "Disabled"));
        toggle.IsEnabled = !plugin.IsBroken; // plugin.json could not be read: nothing to turn on
        toggle.IsCheckedChanged += (_, _) => _host.SetEnabled(plugin, toggle.IsChecked == true);
        return toggle;
    }

    private static string StateName(PluginListState state) => state switch
    {
        PluginListState.Enabled => L.T("pluginsPage.state.enabled", "Enabled"),
        PluginListState.Disabled => L.T("pluginsPage.state.disabled", "Disabled"),
        _ => L.T("pluginsPage.state.all", "All"),
    };

    private Control StateContent()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        row.Children.Add(new TextBlock { Text = StateName(_state), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(Icons.View(Icons.ChevronDown, 10));
        return row;
    }

    private void ChooseState()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var state in Enum.GetValues<PluginListState>())
        {
            var item = new MenuItem { Header = StateName(state), ToggleType = MenuItemToggleType.Radio, IsChecked = state == _state };
            item.Click += (_, _) =>
            {
                _state = state;
                Refresh();
            };
            menu.Items.Add(item);
        }

        menu.ShowAt(_stateButton);
    }

    // ---------- The chosen plugin ----------

    private IEnumerable<Control> DetailsOf(string id)
    {
        if (!_rows.TryGetValue(id, out var row))
        {
            yield break;
        }

        var (item, plugin, entry) = row;
        var version = plugin?.Manifest.Version ?? entry?.Version ?? "";
        var state = plugin is null ? L.T("pluginsPage.notInstalled", "Not installed") : StateText(plugin);
        yield return Details.Head(IconOf(row), item.Name, version.Length > 0 && plugin?.Error is null ? $"{version} · {state}" : state,
            plugin is not null && Problem(row).IsError);
        yield return DetailActions(row);

        if (plugin?.WaitingVersion is { } waiting)
        {
            yield return Details.Caption(L.T("pluginsPage.waitingFor", "Version {0} is installed and starts working after a restart.", waiting));
        }

        if (entry is { Changes.Length: > 0 } && (item.HasUpdate || plugin?.WaitingVersion == entry.Version))
        {
            yield return Details.Section(L.T("pluginsPage.whatsNew", "New in {0}", entry.Version), Details.Text(entry.Changes));
        }

        if (entry is { Screenshots.Count: > 0 })
        {
            yield return new ScreenshotStrip(entry.Screenshots, _host.Screenshots, index => _host.OpenScreenshots(entry, index));
        }

        var readme = ReadmeOf(row);
        if (readme is not null)
        {
            var page = new StackPanel { Spacing = 7 };
            var blocks = HoverMarkdown.Parse(readme);
            MarkdownView.AddBlocks(page, blocks, this);
            for (var i = 1; i < blocks.Count; i++)
            {
                if (blocks[i] is MarkdownParagraph { Heading: true })
                {
                    page.Children[i].Margin = new Thickness(0, 9, 0, 0); // a heading belongs to what is below it
                }
            }

            yield return page;
        }
        else if (item.Description.Length > 0)
        {
            yield return Details.Section(L.T("pluginsPage.about", "Description"), Details.Text(item.Description));
        }

        if (item.Group == PluginGroup.UiLanguages)
        {
            yield return Details.Caption(L.T("pluginsPage.uiLanguages.hint", "The language is chosen in Settings → Appearance and applies after a restart."));
        }

        if (plugin is { IsActive: true })
        {
            if (_host.Commands(plugin) is { Count: > 0 } commands)
            {
                yield return Details.Section(L.T("pluginsPage.commands", "Commands (Ctrl+Shift+P)"),
                    Details.Text(string.Join("\n", commands.Select(c => c.Shortcut is { } keys ? $"{c.Title}   {keys}" : c.Title))));
            }

            if (_host.Details(plugin) is { } more)
            {
                yield return more;
            }
        }

        yield return Details.Section(L.T("pluginsPage.facts", "Details"), Details.Facts(FactsOf(row)));
    }

    /// <summary>In the UI language if there is one, else the plugin's own, else the catalog's (an installed version from before READMEs).</summary>
    private static string? ReadmeOf(Row row) =>
        row.Plugin is { IsBroken: true } ? null
        : L.Current.Readme(row.Item.Id) ?? (row.Plugin is { } plugin ? PluginReadme.Read(plugin.Folder) : null) ?? row.Entry?.Readme;

    /// <summary>What plugin.json and the catalog say about the plugin.</summary>
    private static List<(string, string)> FactsOf(Row row)
    {
        var facts = new List<(string, string)>();
        void Add(string name, IEnumerable<string> values)
        {
            var text = string.Join(", ", values.Distinct(StringComparer.OrdinalIgnoreCase));
            if (text.Length > 0)
            {
                facts.Add((name, text));
            }
        }

        var contributes = row.Plugin?.Manifest.Contributes;
        Add(L.T("pluginsPage.fact.files", "Files"), contributes is null
            ? row.Entry?.Extensions ?? []
            : contributes.Languages.SelectMany(l => l.Extensions.Concat(l.Filenames)));
        Add(L.T("pluginsPage.fact.servers", "Language server"), row.Plugin is { IsActive: true } ? [] : contributes?.LanguageServers.Select(s => s.PackageList) ?? []);
        Add(L.T("pluginsPage.fact.debuggers", "Debugging"), contributes?.Debuggers.Select(d => d.Label) ?? row.Entry?.Debugs ?? []);
        Add(L.T("pluginsPage.fact.tools", "Programs"), contributes?.Tools.Select(t => $"{t.Name} {t.Version}") ?? row.Entry?.Tools.Select(t => t.Name) ?? []);
        facts.Add((L.T("pluginsPage.fact.source", "Source"), row.Plugin switch
        {
            { IsUserInstalled: true } => L.T("pluginsPage.source.user", "Installed by you"),
            not null => L.T("pluginsPage.source.builtIn", "Comes with Atoll"),
            _ => L.T("pluginsPage.source.catalog", "From the catalog"),
        }));
        facts.Add((L.T("pluginsPage.fact.id", "Id"), row.Plugin?.Manifest.Id ?? row.Item.Id));
        return facts;
    }

    private Control DetailActions(Row row)
    {
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        if (row.Plugin?.WaitingVersion is not null)
        {
            var restart = new Button { Content = L.T("catalog.restart", "Restart Atoll"), Classes = { "primary", "small" }, Tag = "restart" };
            ToolTip.SetTip(restart, L.T("catalog.restart.tip", "Open files come back; terminals and running programs are closed"));
            restart.Click += (_, _) => _host.Restart();
            actions.Children.Add(restart);
        }

        if (row.Entry is { } entry && (row.Plugin is null || row.Item.HasUpdate))
        {
            var install = _host.InstallButton(entry, row.Plugin?.Manifest.Version, true);
            install.Tag = "install";
            if (!NeedsNewerIde(entry))
            {
                install.Classes.Add("primary");
            }

            actions.Children.Add(install);
        }

        if (row.Plugin is not { } plugin)
        {
            return actions;
        }

        var toggle = Toggle(plugin);
        toggle.Tag = "toggle";
        toggle.OnContent = L.T("pluginsPage.on", "Enabled");
        toggle.OffContent = L.T("pluginsPage.off", "Disabled");
        toggle.Margin = new Thickness(0, -4, 8, -4);
        actions.Children.Insert(0, toggle);

        if (plugin.IsUserInstalled)
        {
            var remove = new Button { Content = L.T("pluginsPage.remove", "Remove"), Classes = { "small" }, Tag = "remove" };
            remove.Click += (_, _) => _host.Uninstall(plugin);
            actions.Children.Add(remove);
        }

        return actions;
    }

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
