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
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>A row of <see cref="ListDetailsView"/>.</summary>
/// <param name="Icon">As the "icon" of plugin.json: letters or a drawing.</param>
public sealed record ListRow(string Id, string Icon, string Name, string Summary)
{
    /// <summary>Shown instead of the summary: what must not wait until the row is opened.</summary>
    public string? Notice { get; init; }

    /// <summary><see cref="Notice"/> is an error, not just news.</summary>
    public bool IsError { get; init; }

    /// <summary>Turned off: drawn quieter.</summary>
    public bool IsDimmed { get; init; }

    /// <summary>A switch or a button at the end of the row; made anew each time the list is.</summary>
    public Func<Control>? Action { get; init; }
}

public sealed record ListRowGroup(string Id, string Title, IReadOnlyList<ListRow> Rows);

/// <summary>
/// A page of the settings with a list on the left and the chosen item on the right (Plugins, Tools): search,
/// groups that fold, arrow keys. On a narrow page the item opens instead of the list. When the content is
/// made again, the choice, the scrolling and the focus stay.
/// </summary>
public sealed class ListDetailsView : UserControl
{
    /// <summary>Narrower than this, the list and the item do not fit next to each other.</summary>
    private const double TwoColumnsFrom = 600;

    private const double Side = 28;

    private readonly Func<string, IEnumerable<Control>> _detailsOf;
    private readonly string _backText;
    private readonly Grid _body = new();
    private readonly DockPanel _listPane = new();
    private readonly StackPanel _list = new() { Spacing = 2, Margin = new Thickness(0, 0, 8, 20) };
    private readonly ScrollViewer _listScroll;
    private readonly ScrollViewer _detailsPane;
    private readonly StackPanel _details = new() { Spacing = 14, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _filter = new() { Classes = { "sideInput" } };
    private readonly HashSet<string> _folded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Border> _rowViews = new(StringComparer.Ordinal);

    private IReadOnlyList<ListRowGroup> _groups = [];
    private string? _emptyText;
    private bool _wide = true;

    /// <summary>On a narrow page: the item is open, the list is hidden.</summary>
    private bool _opened;

    /// <param name="detailsOf">What to show for a row's id.</param>
    /// <param name="backText">The button that returns to the list on a narrow page.</param>
    /// <param name="besideSearch">A control after the search field, or null.</param>
    public ListDetailsView(Func<string, IEnumerable<Control>> detailsOf, string searchText, string backText, Control? besideSearch = null)
    {
        _detailsOf = detailsOf;
        _backText = backText;

        _filter.PlaceholderText = searchText;
        AutomationProperties.SetName(_filter, searchText);
        _filter.TextChanged += (_, _) => SearchChanged?.Invoke();
        _filter.AddHandler(KeyDownEvent, OnFilterKeyDown, RoutingStrategies.Tunnel);
        var search = new DockPanel { HorizontalSpacing = 6, Margin = new Thickness(0, 0, 8, 8) };
        if (besideSearch is not null)
        {
            DockPanel.SetDock(besideSearch, Dock.Right);
            search.Children.Add(besideSearch);
        }

        search.Children.Add(_filter);
        DockPanel.SetDock(search, Dock.Top);
        _listPane.Children.Add(search);
        _list.KeyDown += OnListKeyDown;
        _listScroll = new ScrollViewer { Content = _list };
        _listPane.Children.Add(_listScroll);

        _detailsPane = new ScrollViewer { Content = _details };
        _body.Children.Add(_listPane);
        _body.Children.Add(_detailsPane);

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        layout.Children.Add(Header);
        Grid.SetRow(_body, 1);
        layout.Children.Add(_body);
        Content = layout;

        KeyDown += OnPageKeyDown;
        SizeChanged += (_, e) => LayoutPanes(e.NewSize.Width);
        LayoutPanes(double.PositiveInfinity);
    }

    /// <summary>The title, buttons and notes above both columns.</summary>
    public StackPanel Header { get; } = new() { Spacing = 12, Margin = new Thickness(Side, 22, Side, 12) };

    public string SearchText => _filter.Text?.Trim() ?? "";

    public event Action? SearchChanged;

    /// <summary>The id of the chosen row.</summary>
    public string? Selected { get; private set; }

    /// <summary>Puts the cursor into the search field (Ctrl+F).</summary>
    public void FocusSearch()
    {
        CloseDetails();
        _filter.Focus();
        _filter.SelectAll();
    }

    /// <summary>Another list comes: start from its top and its first row.</summary>
    public void Restart()
    {
        Selected = null;
        _listScroll.Offset = default;
    }

    /// <summary>Shows the list and the chosen item again.</summary>
    /// <param name="emptyText">Shown when there are no rows.</param>
    /// <param name="exists">
    /// Whether an id still means something: the chosen item stays open while it does, also when it left the list
    /// (just installed, filtered out).
    /// </param>
    public void Show(IReadOnlyList<ListRowGroup> groups, string? emptyText, Func<string, bool> exists)
    {
        var focused = FocusedTag();
        _groups = groups;
        _emptyText = emptyText;
        ShowList();
        if (Selected is null || !exists(Selected))
        {
            Selected = groups.SelectMany(g => g.Rows).FirstOrDefault()?.Id;
            _opened = false;
            _detailsPane.Offset = default;
        }

        ShowDetails();
        MarkSelected();
        ShowPanes();
        RestoreFocus(focused);
    }

    // ---------- The list ----------

    private void ShowList()
    {
        _list.Children.Clear();
        _rowViews.Clear();
        foreach (var group in _groups)
        {
            // Searching looks everywhere: a folded group must not hide what was found.
            var open = !_folded.Contains(group.Id) || SearchText.Length > 0;
            _list.Children.Add(GroupHeader(group, open));
            if (!open)
            {
                continue;
            }

            foreach (var row in group.Rows)
            {
                var view = RowView(row);
                _rowViews[row.Id] = view;
                _list.Children.Add(view);
            }
        }

        if (_groups.Count == 0 && _emptyText is not null)
        {
            _list.Children.Add(Details.Caption(_emptyText));
        }
    }

    private Control GroupHeader(ListRowGroup group, bool open)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(Icons.Folding(open));
        content.Children.Add(new TextBlock { Text = $"{group.Title} · {group.Rows.Count}", Classes = { "header" }, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button
        {
            Content = content,
            Classes = { "flat", "small" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, _list.Children.Count == 0 ? 0 : 8, 0, 2),
            Tag = "group:" + group.Id,
        };
        AutomationProperties.SetName(button, $"{group.Title}, {group.Rows.Count}");
        button.Click += (_, _) =>
        {
            if (!_folded.Remove(group.Id))
            {
                _folded.Add(group.Id);
            }

            var focused = FocusedTag();
            ShowList();
            MarkSelected();
            RestoreFocus(focused);
        };
        return button;
    }

    private Border RowView(ListRow row)
    {
        var name = new TextBlock { Text = row.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var second = new TextBlock
        {
            Text = (row.Notice ?? row.Summary).ReplaceLineEndings(" "),
            Classes = { "caption" },
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        second.Classes.Set("error", row.IsError);
        second.Classes.Set("accent", row.Notice is not null && !row.IsError);

        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(name);
        texts.Children.Add(second);
        var icon = PluginIconView.Create(row.Icon, 32);
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
        content.Children.Add(icon);
        Grid.SetColumn(texts, 1);
        content.Children.Add(texts);
        if (row.IsDimmed)
        {
            icon.Opacity = 0.5;
            name.Classes.Add("muted");
        }

        var open = new Button { Content = content, Classes = { "pluginRow" }, Tag = "row:" + row.Id };
        AutomationProperties.SetName(open, $"{row.Name}. {row.Notice ?? row.Summary}");
        ToolTip.SetTip(open, row.Notice);
        open.Click += (_, _) => Choose(row.Id, open: true);

        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        line.Children.Add(open);
        if (row.Action?.Invoke() is { } action)
        {
            action.Tag = "action:" + row.Id;
            action.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(action, 1);
            line.Children.Add(action);
        }

        return new Border { Classes = { "pluginRow" }, Child = line };
    }

    private void MarkSelected()
    {
        foreach (var (id, view) in _rowViews)
        {
            view.Classes.Set("selected", _wide && id == Selected);
        }
    }

    // ---------- The chosen item ----------

    /// <param name="open">Also shows it on a narrow page, instead of the list.</param>
    private void Choose(string id, bool open)
    {
        if (Selected != id)
        {
            Selected = id;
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
        if (Selected is { } id)
        {
            Find("row:" + id)?.Focus();
        }
    }

    private void ShowDetails()
    {
        _details.Children.Clear();
        if (!_wide)
        {
            var back = new Button { Content = Icons.WithText(Icons.Back, _backText), Classes = { "flat", "small" }, Tag = "back", Margin = new Thickness(-8, 0, 0, 0) };
            back.Click += (_, _) => CloseDetails();
            _details.Children.Add(back);
        }

        if (Selected is { } id)
        {
            _details.Children.AddRange(_detailsOf(id));
        }
    }

    // ---------- One or two columns ----------

    private void LayoutPanes(double width)
    {
        var wide = width >= TwoColumnsFrom;
        if (wide)
        {
            var list = double.IsFinite(width) ? Math.Clamp(width * 0.42, 280, 640) : 340;
            _body.ColumnDefinitions = [new ColumnDefinition(new GridLength(list)), new ColumnDefinition(GridLength.Star)];
        }
        else
        {
            _body.ColumnDefinitions = [new ColumnDefinition(GridLength.Star)];
        }

        Grid.SetColumn(_detailsPane, wide ? 1 : 0);
        _listPane.Margin = new Thickness(Side, 0, wide ? 0 : Side - 8, 0);
        if (wide != _wide)
        {
            _wide = wide;
            _opened = false;
            ShowDetails(); // with or without the button back
            MarkSelected();
        }

        ShowPanes();
    }

    private void ShowPanes()
    {
        var alone = !_wide && _opened;
        Header.IsVisible = !alone;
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

    /// <summary>The arrows go from row to row; next to the list, the item opens at once.</summary>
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

    /// <summary>The content was made again: the keyboard goes on from the same place, or from the chosen row if that is gone.</summary>
    private void RestoreFocus(string? tag)
    {
        if (tag is not null)
        {
            (Find(tag) ?? Find("toggle") ?? Find("row:" + Selected))?.Focus();
        }
    }
}

/// <summary>The parts the right side of <see cref="ListDetailsView"/> is made of.</summary>
public static class Details
{
    public static TextBlock Caption(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "caption" } };

    public static Control Text(string text) => new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap };

    /// <summary>The icon, the name and a line about the state.</summary>
    public static Control Head(string icon, string name, string state, bool isError = false)
    {
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14 };
        head.Children.Add(PluginIconView.Create(icon, 48));
        var names = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }.WithFontSize(UiFont.Title));
        var line = Caption(state);
        line.Classes.Set("error", isError);
        names.Children.Add(line);
        Grid.SetColumn(names, 1);
        head.Children.Add(names);
        return head;
    }

    public static WrapPanel Buttons(params Control[] buttons)
    {
        var panel = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        panel.Children.AddRange(buttons);
        return panel;
    }

    public static Control Section(string title, Control content)
    {
        var section = new StackPanel { Spacing = 6 };
        section.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold });
        section.Children.Add(content);
        return section;
    }

    /// <summary>Names on the left, values on the right.</summary>
    public static Control Facts(IReadOnlyList<(string Name, string Value)> facts)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 18, RowSpacing = 6 };
        foreach (var (name, value) in facts)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = name, Classes = { "muted" } };
            var text = Text(value);
            Grid.SetRow(label, row);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            grid.Children.Add(label);
            grid.Children.Add(text);
        }

        return grid;
    }
}
