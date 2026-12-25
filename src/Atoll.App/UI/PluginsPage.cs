using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Atoll.App.Plugins;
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

    public required Action Restart { get; init; }

    public required IReadOnlyList<PluginsPageAction> Actions { get; init; }
}

/// <summary>
/// The Plugins page: the list on the left (installed, catalog, updates), the chosen plugin on the right; on a
/// narrow page the plugin opens instead of the list. Turning a plugin on loads it right away; turning it off
/// removes its tabs and commands at once, and its code leaves memory at the next start.
/// </summary>
public sealed class PluginsPage : UserControl
{
    /// <summary>Narrower than this, the list and the plugin do not fit next to each other.</summary>
    private const double TwoColumnsFrom = 600;

    private const double Side = 28;

    /// <summary>A plugin of the page: installed, in the catalog, or both.</summary>
    private sealed record Row(PluginListItem Item, PluginInfo? Plugin, CatalogEntry? Entry);

    private readonly PluginsPageHost _host;
    private readonly Grid _body = new();
    private readonly StackPanel _header = new() { Spacing = 12, Margin = new Thickness(Side, 22, Side, 12) };
    private readonly StackPanel _notes = new() { Spacing = 8 };
    private readonly DockPanel _listPane = new();
    private readonly StackPanel _list = new() { Spacing = 2, Margin = new Thickness(0, 0, 8, 20) };
    private readonly ScrollViewer _detailsPane;
    private readonly StackPanel _details = new() { Spacing = 14, MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _filter = new() { Classes = { "sideInput" }, PlaceholderText = L.T("pluginsPage.filter", "Find a plugin") };
    private readonly Button _stateButton = new() { Classes = { "flat", "small" }, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly Dictionary<PluginListTab, Button> _tabs = new();
    private readonly HashSet<PluginGroup> _folded = new();
    private readonly Dictionary<string, Border> _rowViews = new(StringComparer.Ordinal);

    private Dictionary<string, Row> _rows = new(StringComparer.Ordinal);
    private PluginListTab _tab = PluginListTab.Installed;
    private PluginListState _state = PluginListState.All;
    private string? _selected;
    private bool _wide = true;

    /// <summary>On a narrow page: the plugin is open, the list is hidden.</summary>
    private bool _opened;

    public PluginsPage(PluginsPageHost host)
    {
        _host = host;

        var buttons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        foreach (var action in host.Actions)
        {
            var button = new Button { Content = action.Title, Classes = { "small" } };
            ToolTip.SetTip(button, action.Tip);
            button.Click += (_, _) => action.Click();
            buttons.Children.Add(button);
        }

        var title = new TextBlock { Text = L.T("pluginsPage.title", "Plugins"), FontWeight = FontWeight.SemiBold }.WithFontSize(UiFont.Title);
        _header.Children.Add(new SideBySide(title, buttons, minMain: 120));

        var tabs = new WrapPanel { ItemSpacing = 4, LineSpacing = 4 };
        foreach (var tab in Enum.GetValues<PluginListTab>())
        {
            var button = new Button { Classes = { "segment" } };
            button.Click += (_, _) => ShowTab(tab);
            _tabs[tab] = button;
            tabs.Children.Add(button);
        }

        _header.Children.Add(tabs);
        _header.Children.Add(_notes);

        AutomationProperties.SetName(_filter, L.T("pluginsPage.filter", "Find a plugin"));
        _filter.TextChanged += (_, _) => Refresh();
        _filter.AddHandler(KeyDownEvent, OnFilterKeyDown, RoutingStrategies.Tunnel);
        _stateButton.Click += (_, _) => ChooseState();
        var search = new DockPanel { HorizontalSpacing = 6, Margin = new Thickness(0, 0, 8, 8) };
        DockPanel.SetDock(_stateButton, Dock.Right);
        search.Children.Add(_stateButton);
        search.Children.Add(_filter);
        DockPanel.SetDock(search, Dock.Top);
        _listPane.Children.Add(search);
        _list.KeyDown += OnListKeyDown;
        _listPane.Children.Add(new ScrollViewer { Content = _list });

        _detailsPane = new ScrollViewer { Content = _details };
        _body.Children.Add(_listPane);
        _body.Children.Add(_detailsPane);

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        layout.Children.Add(_header);
        Grid.SetRow(_body, 1);
        layout.Children.Add(_body);
        Content = layout;

        KeyDown += OnPageKeyDown;
        SizeChanged += (_, e) => LayoutPanes(e.NewSize.Width);
        LayoutPanes(double.PositiveInfinity);
    }

    /// <summary>Puts the cursor into the search field (Ctrl+F).</summary>
    public void FocusSearch()
    {
        CloseDetails();
        _filter.Focus();
        _filter.SelectAll();
    }

    /// <summary>Rebuilds the lists from the current state of the plugins and the catalog; the choice, the scrolling and the focus stay.</summary>
    public void Refresh()
    {
        var focused = FocusedTag();
        var catalog = _host.Catalog();
        _rows = Rows(catalog);

        _notes.Children.Clear();
        if (catalog.Restart is { } restart)
        {
            _notes.Children.Add(restart);
        }

        if (catalog.Note is { } note)
        {
            _notes.Children.Add(Caption(note));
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

        var groups = PluginList.Build(_rows.Values.Select(r => r.Item), _tab, _state, _filter.Text ?? "");
        ShowList(groups, catalog.Note is not null);

        // The chosen plugin stays while it exists, also when it leaves the list (just installed, filtered out).
        if (_selected is null || !_rows.ContainsKey(_selected))
        {
            _selected = groups.SelectMany(g => g.Items).FirstOrDefault()?.Id;
            _opened = false;
            _detailsPane.Offset = default;
        }

        ShowDetails();
        MarkSelected();
        ShowPanes();
        RestoreFocus(focused);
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
        _selected = null; // the first one of the tab
        ((ScrollViewer)_listPane.Children[1]).Offset = default;
        Refresh();
    }

    private void ShowList(IReadOnlyList<PluginListGroup> groups, bool hasNote)
    {
        _list.Children.Clear();
        _rowViews.Clear();
        foreach (var group in groups)
        {
            // Searching looks everywhere: a folded group must not hide what was found.
            var open = !_folded.Contains(group.Group) || SearchText.Length > 0;
            _list.Children.Add(GroupHeader(group, open));
            if (!open)
            {
                continue;
            }

            foreach (var item in group.Items)
            {
                var view = RowView(_rows[item.Id]);
                _rowViews[item.Id] = view;
                _list.Children.Add(view);
            }
        }

        if (groups.Count > 0)
        {
            return;
        }

        var filtered = SearchText.Length > 0 || (_tab == PluginListTab.Installed && _state != PluginListState.All);
        if (filtered || _tab == PluginListTab.Installed)
        {
            _list.Children.Add(Caption(filtered
                ? L.T("pluginsPage.nothingFound", "Nothing found")
                : L.T("pluginsPage.noPlugins", "No plugins found. The IDE looks for them in {0}", _host.Manager().Folder)));
        }
        else if (!hasNote) // the note says why there is no catalog
        {
            _list.Children.Add(Caption(_tab == PluginListTab.Updates
                ? L.T("pluginsPage.upToDate", "All plugins are up to date")
                : L.T("pluginsPage.catalogEmpty", "Everything in the catalog is already installed")));
        }
    }

    private string SearchText => _filter.Text?.Trim() ?? "";

    private Control GroupHeader(PluginListGroup group, bool open)
    {
        var name = group.Group switch
        {
            PluginGroup.Features => L.T("pluginsPage.group.features", "IDE Features"),
            PluginGroup.Languages => L.T("pluginsPage.group.languages", "Languages"),
            _ => L.T("pluginsPage.group.uiLanguages", "Interface Languages"),
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(Icons.Folding(open));
        content.Children.Add(new TextBlock { Text = $"{name} · {group.Items.Count}", Classes = { "header" }, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button
        {
            Content = content,
            Classes = { "flat", "small" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, _list.Children.Count == 0 ? 0 : 8, 0, 2),
            Tag = "group:" + group.Group,
        };
        AutomationProperties.SetName(button, $"{name}, {group.Items.Count}");
        button.Click += (_, _) =>
        {
            if (!_folded.Remove(group.Group))
            {
                _folded.Add(group.Group);
            }

            Refresh();
        };
        return button;
    }

    private Border RowView(Row row)
    {
        var (item, plugin, entry) = row;
        var name = new TextBlock { Text = item.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var (problem, isError) = Problem(row);
        var second = new TextBlock
        {
            Text = PluginList.SummaryOf(problem ?? item.Summary, ""),
            Classes = { "caption" },
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        second.Classes.Set("error", isError);
        second.Classes.Set("accent", problem is not null && !isError);

        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(name);
        texts.Children.Add(second);
        var icon = PluginIconView.Create(IconOf(row), item.Name, 32);
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
        content.Children.Add(icon);
        Grid.SetColumn(texts, 1);
        content.Children.Add(texts);
        if (plugin is { IsActive: false })
        {
            icon.Opacity = 0.5;
            name.Classes.Add("muted");
        }

        var open = new Button { Content = content, Classes = { "pluginRow" }, Tag = "row:" + item.Id };
        AutomationProperties.SetName(open, $"{item.Name}. {problem ?? item.Summary}");
        ToolTip.SetTip(open, problem);
        open.Click += (_, _) => Choose(item.Id, open: true);

        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        line.Children.Add(open);
        if (RowAction(row) is { } action)
        {
            action.Tag = "action:" + item.Id;
            action.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(action, 1);
            line.Children.Add(action);
        }

        return new Border { Classes = { "pluginRow" }, Child = line };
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

    private Control? RowAction(Row row)
    {
        if (row.Plugin is { } plugin && _tab != PluginListTab.Updates)
        {
            var toggle = Toggle(plugin);
            toggle.Margin = new Thickness(6, -4, -4, -4); // air at the row's edge
            return toggle;
        }

        if (row.Entry is not { } entry || NeedsNewerIde(entry))
        {
            return null;
        }

        var button = _host.InstallButton(entry, row.Plugin?.Manifest.Version, false);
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

    private void MarkSelected()
    {
        foreach (var (id, view) in _rowViews)
        {
            view.Classes.Set("selected", _wide && id == _selected);
        }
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

    /// <param name="open">Also shows it on a narrow page, instead of the list.</param>
    private void Choose(string id, bool open)
    {
        if (_selected != id)
        {
            _selected = id;
            _detailsPane.Offset = default;
            ShowDetails();
            MarkSelected();
        }

        if (open && !_wide)
        {
            _opened = true;
            ShowPanes();
            Find("back")?.Focus();
        }
    }

    private void CloseDetails()
    {
        if (!_opened)
        {
            return;
        }

        _opened = false;
        ShowPanes();
        if (_selected is { } id)
        {
            Find("row:" + id)?.Focus();
        }
    }

    private void ShowDetails()
    {
        _details.Children.Clear();
        if (!_wide)
        {
            var back = new Button { Content = Icons.WithText(Icons.Back, L.T("pluginsPage.back", "All Plugins")), Classes = { "flat", "small" }, Tag = "back", Margin = new Thickness(-8, 0, 0, 0) };
            back.Click += (_, _) => CloseDetails();
            _details.Children.Add(back);
        }

        if (_selected is null || !_rows.TryGetValue(_selected, out var row))
        {
            return;
        }

        var (item, plugin, entry) = row;
        var version = plugin?.Manifest.Version ?? entry?.Version ?? "";

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14 };
        head.Children.Add(PluginIconView.Create(IconOf(row), item.Name, 48));
        var names = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }.WithFontSize(UiFont.Title));
        var state = plugin is null ? L.T("pluginsPage.notInstalled", "Not installed") : StateText(plugin);
        var stateLine = Caption(version.Length > 0 && plugin?.Error is null ? $"{version} · {state}" : state);
        stateLine.Classes.Set("error", plugin is not null && Problem(row).IsError);
        names.Children.Add(stateLine);
        Grid.SetColumn(names, 1);
        head.Children.Add(names);
        _details.Children.Add(head);
        _details.Children.Add(DetailActions(row));

        if (plugin?.WaitingVersion is { } waiting)
        {
            _details.Children.Add(Caption(L.T("pluginsPage.waitingFor", "Version {0} is installed and starts working after a restart.", waiting)));
        }

        if (entry is { Changes.Length: > 0 } && (item.HasUpdate || plugin?.WaitingVersion == entry.Version))
        {
            AddSection(L.T("pluginsPage.whatsNew", "New in {0}", entry.Version), Text(entry.Changes));
        }

        if (item.Description.Length > 0)
        {
            AddSection(L.T("pluginsPage.about", "Description"), Text(item.Description));
        }

        if (item.Group == PluginGroup.UiLanguages)
        {
            _details.Children.Add(Caption(L.T("pluginsPage.uiLanguages.hint", "The language is chosen in Settings → Appearance and applies after a restart.")));
        }

        if (plugin is { IsActive: true } && _host.Details(plugin) is { } more)
        {
            _details.Children.Add(more);
        }

        var facts = new List<string>();
        facts.Add(plugin switch
        {
            { IsUserInstalled: true } => L.T("pluginsPage.source.user", "Installed by you"),
            not null => L.T("pluginsPage.source.builtIn", "Comes with Atoll"),
            _ => L.T("pluginsPage.source.catalog", "From the catalog"),
        });
        facts.Add(plugin?.Manifest.Id ?? entry?.Id ?? "");
        _details.Children.Add(Caption(string.Join(" · ", facts)));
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

    private void AddSection(string title, Control content)
    {
        var section = new StackPanel { Spacing = 4 };
        section.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold });
        section.Children.Add(content);
        _details.Children.Add(section);
    }

    private static Control Text(string text) => new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Caption(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "caption" } };

    // ---------- One or two columns ----------

    private void LayoutPanes(double width)
    {
        var wide = width >= TwoColumnsFrom;
        if (wide)
        {
            var list = double.IsFinite(width) ? Math.Clamp(width * 0.42, 280, 420) : 340;
            _body.ColumnDefinitions = [new ColumnDefinition(new GridLength(list)), new ColumnDefinition(GridLength.Star)];
        }
        else
        {
            _body.ColumnDefinitions = [new ColumnDefinition(GridLength.Star)];
        }

        Grid.SetColumn(_detailsPane, wide ? 1 : 0);
        _listPane.Margin = new Thickness(Side, 0, wide ? 0 : Side - 8, 0);
        if (wide == _wide)
        {
            ShowPanes();
            return;
        }

        _wide = wide;
        _opened = false;
        ShowDetails(); // with or without "All Plugins"
        MarkSelected();
        ShowPanes();
    }

    private void ShowPanes()
    {
        var alone = !_wide && _opened;
        _header.IsVisible = !alone;
        _listPane.IsVisible = !alone;
        _detailsPane.IsVisible = _wide || alone;
        _details.Margin = _wide ? new Thickness(20, 0, Side, 24) : new Thickness(Side, 16, Side, 24);
    }

    // ---------- Keys and focus ----------

    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        if (_opened)
        {
            CloseDetails();
            e.Handled = true;
        }
        else if (SearchText.Length > 0)
        {
            _filter.Text = "";
            e.Handled = true;
        }
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && _rowViews.Count > 0)
        {
            MoveTo(0);
            e.Handled = true;
        }
    }

    /// <summary>The arrows go from plugin to plugin; next to the list, the plugin opens at once.</summary>
    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        var ids = _rowViews.Keys.ToList();
        var current = ids.FindIndex(id => _rowViews[id].IsKeyboardFocusWithin);
        if (current < 0 || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        int? target = e.Key switch
        {
            Key.Down => current + 1,
            Key.Up => current - 1,
            Key.Home => 0,
            Key.End => ids.Count - 1,
            _ => null,
        };
        if (target is not { } index)
        {
            return;
        }

        e.Handled = true;
        if (index < 0)
        {
            _filter.Focus();
        }
        else if (index < ids.Count)
        {
            MoveTo(index);
        }
    }

    private void MoveTo(int index)
    {
        var id = _rowViews.Keys.ElementAt(index);
        Find("row:" + id)?.Focus(NavigationMethod.Directional);
        Choose(id, open: false);
    }

    private Control? Find(string tag) =>
        this.GetLogicalDescendants().OfType<Control>().FirstOrDefault(c => c.Tag is string own && own == tag);

    private string? FocusedTag() =>
        IsKeyboardFocusWithin && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control { Tag: string tag } ? tag : null;

    /// <summary>The lists were made again: the keyboard goes on from the same place, or from the chosen plugin if that is gone.</summary>
    private void RestoreFocus(string? tag)
    {
        if (tag is not null)
        {
            (Find(tag) ?? Find("toggle") ?? Find("row:" + _selected))?.Focus();
        }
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
