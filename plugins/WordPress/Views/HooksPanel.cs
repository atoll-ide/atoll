using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WordPressPlugin.Core;

namespace WordPressPlugin.Views;

/// <summary>
/// The Hooks tab: every action and filter of the folder by name, how many places hook into it and fire it;
/// a click on a hook shows its places, a click on a place opens it. Read by text in the background.
/// </summary>
internal sealed class HooksPanel : DockPanel
{
    private const int MaxHooksShown = 1500;

    private readonly IIdeHost _host;
    private readonly TextBox _filter;
    private readonly TextBlock _summary;
    private readonly ListBox _list;
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private List<HookPlace> _places = new();
    private CancellationTokenSource? _scan;
    private string? _folder;

    public HooksPanel(IIdeHost host)
    {
        _host = host;
        Margin = new Thickness(8, 4, 8, 8);

        var refresh = new Button { Classes = { "icon" }, Content = Icons.View(Icons.Refresh, 16), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(refresh, L.T("wordpress.hooks.refresh", "Read the hooks again"));
        refresh.Click += (_, _) => Rescan();
        _filter = new TextBox { Classes = { "sideInput" }, PlaceholderText = L.T("wordpress.hooks.find", "Find a hook") };
        _filter.TextChanged += (_, _) => Fill();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(refresh, Dock.Right);
        top.Children.Add(refresh);
        top.Children.Add(_filter);
        DockPanel.SetDock(top, Dock.Top);
        Children.Add(top);

        _summary = new TextBlock { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 2, 6) };
        DockPanel.SetDock(_summary, Dock.Top);
        Children.Add(_summary);

        _list = new ListBox { Classes = { "tree" } };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        _list.Tapped += (_, _) => Open(_list.SelectedItem as Control);
        // On the way down: the ListBox takes Enter for itself before a usual handler sees it.
        _list.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                Open(_list.SelectedItem as Control);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Children.Add(_list);
    }

    /// <summary>Reads the folder when it is another one than last time (or never read).</summary>
    public void ShowFolder(string? folder)
    {
        if (!string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase) || _places.Count == 0 && _scan is null)
        {
            _folder = folder;
            _expanded.Clear();
            Rescan();
        }
    }

    /// <summary>A saved file: only its places are read again.</summary>
    public void FileSaved(string file)
    {
        if (_folder is null || _scan is not null || !file.EndsWith(".php", StringComparison.OrdinalIgnoreCase)
            || !file.StartsWith(_folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _places = _places.Where(p => !p.File.Equals(file, StringComparison.OrdinalIgnoreCase)).Concat(HookScanner.ScanFile(file)).ToList();
        Fill();
    }

    public void Rescan()
    {
        _scan?.Cancel();
        if (_folder is null)
        {
            _places = new();
            _summary.Text = L.T("wordpress.hooks.noFolder", "Open a WordPress folder to see its hooks.");
            Fill();
            return;
        }

        var cts = _scan = new CancellationTokenSource();
        var folder = _folder;
        _summary.Text = L.T("wordpress.hooks.reading", "Reading the hooks…");
        _ = Task.Run(() => HookScanner.Scan(folder, cts.Token), cts.Token).ContinueWith(t =>
        {
            if (cts.IsCancellationRequested || !ReferenceEquals(_scan, cts))
            {
                return;
            }

            _scan = null;
            _places = t.IsCompletedSuccessfully ? t.Result : new();
            Fill();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Fill()
    {
        if (_scan is not null)
        {
            return;
        }

        var text = (_filter.Text ?? "").Trim();
        var groups = _places
            .GroupBy(p => p.Hook, StringComparer.Ordinal)
            .Where(g => text.Length == 0 || g.Key.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var all = _places.Select(p => p.Hook).Distinct(StringComparer.Ordinal).Count();
        _summary.Text = all == 0
            ? L.T("wordpress.hooks.none", "No add_action, add_filter, do_action or apply_filters calls found.")
            : text.Length == 0
                ? L.Plural("wordpress.hooks.count", all, "{0} hook in {1} places", "{0} hooks in {1} places", _places.Count)
                : L.T("wordpress.hooks.filtered", "{0} of {1}", groups.Count, all);

        var rows = new List<Control>();
        foreach (var group in groups.Take(MaxHooksShown))
        {
            rows.Add(HookRow(group.Key, group.ToList()));
            if (_expanded.Contains(group.Key))
            {
                rows.AddRange(group.OrderBy(p => p.Use).ThenBy(p => p.File, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Line).Select(PlaceRow));
            }
        }

        if (groups.Count > MaxHooksShown)
        {
            rows.Add(new TextBlock { Classes = { "caption" }, Text = L.T("wordpress.hooks.more", "…and {0} more: narrow the search", groups.Count - MaxHooksShown) });
        }

        _list.ItemsSource = rows;
    }

    private Control HookRow(string hook, List<HookPlace> places)
    {
        var adds = places.Count(p => p.Use == HookUse.Adds);
        var fires = places.Count(p => p.Use == HookUse.Fires);
        var counts = string.Join(" · ", new[]
        {
            adds > 0 ? L.T("wordpress.hooks.adds", "{0} hooked", adds) : null,
            fires > 0 ? L.T("wordpress.hooks.fires", "{0} fired", fires) : null,
        }.Where(s => s is not null));

        var open = _expanded.Contains(hook);
        var chevron = Icons.View(Icons.Chevron, 12);
        chevron.RenderTransform = open ? new RotateTransform(90) : null;
        chevron.Margin = new Thickness(0, 0, 4, 0);
        var name = new TextBlock { Text = hook, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var count = new TextBlock { Text = counts, Classes = { "caption" }, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var row = new DockPanel { Tag = hook };
        DockPanel.SetDock(chevron, Dock.Left);
        DockPanel.SetDock(count, Dock.Right);
        row.Children.Add(chevron);
        row.Children.Add(count);
        row.Children.Add(name);
        ToolTip.SetTip(row, hook);
        return row;
    }

    private Control PlaceRow(HookPlace place)
    {
        var relative = _folder is null ? place.File : Path.GetRelativePath(_folder, place.File);
        var function = new TextBlock { Text = place.Function, FontWeight = place.Use == HookUse.Fires ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center };
        var where = new TextBlock { Text = relative + ":" + (place.Line + 1), Classes = { "caption" }, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var text = new DockPanel { Margin = new Thickness(20, 0, 0, 0) };
        DockPanel.SetDock(function, Dock.Left);
        text.Children.Add(function);
        text.Children.Add(where);
        var row = new Border { Child = text, Tag = place };
        ToolTip.SetTip(row, place.File + ":" + (place.Line + 1));
        return row;
    }

    private void Open(Control? row)
    {
        switch (row?.Tag)
        {
            case string hook:
                if (!_expanded.Remove(hook))
                {
                    _expanded.Add(hook);
                }

                var index = _list.SelectedIndex;
                Fill();
                _list.SelectedIndex = index;
                break;
            case HookPlace place:
                _ = _host.OpenFileAtAsync(place.File, place.Line, place.Column);
                break;
        }
    }
}
