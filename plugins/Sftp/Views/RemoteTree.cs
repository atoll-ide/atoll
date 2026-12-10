using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SftpPlugin.Core;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace SftpPlugin.Views;

/// <summary>
/// Folders (and files) of the server as a tree that loads a folder when it is opened. Two uses:
/// choosing the sync folder (folders only, click selects) and exclusions (everything under the sync
/// folder, with a tick box: unticked — not synced).
/// </summary>
internal sealed class RemoteTree : UserControl
{
    public enum TreeMode
    {
        PickFolder,
        Exclusions,
    }

    /// <summary>A folder with more entries shows only this many (an uploads folder may hold thousands).</summary>
    private const int MaxShown = 300;

    private readonly TreeMode _mode;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<RemoteEntry>>> _list;
    private readonly StackPanel _rows = new();
    private readonly List<Node> _visible = new();
    private CancellationTokenSource _loading = new();
    private Node? _selected;
    private string _root = "/";
    private bool _updatingTicks;

    /// <summary>Picking: the folder the user clicked (absolute path).</summary>
    public event Action<string>? FolderChosen;

    /// <summary>Exclusions: an item was ticked (false) or unticked (true); relative path, is a folder.</summary>
    public event Action<string, bool, bool>? ExclusionChanged;

    /// <summary>Exclusions: whether the rules exclude an item, and whether a parent folder is excluded.</summary>
    public Func<string, bool, bool>? IsExcluded { get; set; }

    public Func<string, bool>? IsParentExcluded { get; set; }

    public RemoteTree(TreeMode mode, Func<string, CancellationToken, Task<IReadOnlyList<RemoteEntry>>> list)
    {
        _mode = mode;
        _list = list;
        Content = new Border
        {
            Classes = { "surface" },
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4),
            Child = new ScrollViewer
            {
                Content = _rows,
                Height = mode == TreeMode.PickFolder ? 190 : 230,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            },
        };
    }

    /// <summary>Text instead of the tree (not connected yet, or an error).</summary>
    public void ShowMessage(string text)
    {
        _loading.Cancel();
        _visible.Clear();
        _rows.Children.Clear();
        _rows.Children.Add(new TextBlock { Text = text, Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6) });
    }

    /// <summary>
    /// Picking: the whole server from "/", opened down to <paramref name="selectPath"/>, which is selected.
    /// Exclusions: the content of <paramref name="root"/>.
    /// </summary>
    public async Task ShowAsync(string root, string? selectPath = null)
    {
        _loading.Cancel();
        _loading = new CancellationTokenSource();
        var token = _loading.Token;
        _root = root;
        _visible.Clear();
        _rows.Children.Clear();
        _selected = null;

        if (_mode == TreeMode.Exclusions)
        {
            await LoadChildrenAsync(null, root, depth: 0, token);
            return;
        }

        var top = new Node("/", "/", true, 0);
        Insert(0, top);
        await ExpandAsync(top, token);
        if (selectPath is null)
        {
            return;
        }

        // Open each folder on the way to the selected one.
        var node = top;
        var parts = selectPath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            var child = node.Children?.FirstOrDefault(c => c.IsDirectory && c.Name == part);
            if (child is null || token.IsCancellationRequested)
            {
                break;
            }

            node = child;
            if (part != parts[^1])
            {
                await ExpandAsync(node, token);
            }
        }

        Select(node);
        node.Row?.BringIntoView();
    }

    /// <summary>Exclusions: the rules changed — update every tick box.</summary>
    public void RefreshTicks()
    {
        foreach (var node in _visible)
        {
            UpdateTick(node);
        }
    }

    // ---------- nodes ----------

    private sealed class Node(string path, string name, bool isDirectory, int depth)
    {
        public string Path { get; } = path;
        public string Name { get; } = name;
        public bool IsDirectory { get; } = isDirectory;
        public int Depth { get; } = depth;
        public bool Expanded { get; set; }
        public List<Node>? Children { get; set; }
        public Control? Row { get; set; }
        public Border? Chevron { get; set; }
        public CheckBox? Tick { get; set; }
        public bool IsMessage { get; init; }
    }

    private string RelativeOf(Node node) => RemoteBrowsing.Relative(_root, node.Path) ?? node.Name;

    private async Task LoadChildrenAsync(Node? parent, string path, int depth, CancellationToken token)
    {
        var index = parent is null ? 0 : _visible.IndexOf(parent) + 1;
        var loading = new Node(path + "/…", L.T("sftp.tree.loading", "loading…"), false, depth) { IsMessage = true };
        Insert(index, loading);
        IReadOnlyList<RemoteEntry> entries;
        try
        {
            entries = await _list(path, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Remove(loading);
            Insert(index, new Node(path + "/!", ex.Message, false, depth) { IsMessage = true });
            return;
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        Remove(loading);
        var shown = _mode == TreeMode.PickFolder ? entries.Where(e => e.IsDirectory).ToList() : entries.ToList();
        var children = shown.Take(MaxShown)
            .Select(e => new Node(SyncPaths.ToRemote(path, e.Name), e.Name, e.IsDirectory, depth))
            .ToList();
        if (parent is not null)
        {
            parent.Children = children;
        }

        foreach (var child in children)
        {
            Insert(index++, child);
        }

        if (shown.Count > MaxShown)
        {
            Insert(index, new Node(path + "/+", L.T("sftp.tree.more", "… and {0} more", shown.Count - MaxShown), false, depth) { IsMessage = true });
        }
        else if (shown.Count == 0)
        {
            Insert(index, new Node(path + "/0", _mode == TreeMode.PickFolder ? L.T("sftp.tree.noFolders", "(no folders)") : L.T("sftp.tree.empty", "(empty)"), false, depth) { IsMessage = true });
        }
    }

    private async Task ExpandAsync(Node node, CancellationToken token)
    {
        if (!node.IsDirectory || node.Expanded)
        {
            return;
        }

        node.Expanded = true;
        UpdateChevron(node);
        if (node.Children is null)
        {
            await LoadChildrenAsync(node, node.Path, node.Depth + 1, token);
        }
        else
        {
            var index = _visible.IndexOf(node) + 1;
            foreach (var child in node.Children)
            {
                Insert(index++, child);
            }
        }
    }

    private void Collapse(Node node)
    {
        node.Expanded = false;
        UpdateChevron(node);
        var index = _visible.IndexOf(node) + 1;
        while (index < _visible.Count && _visible[index].Depth > node.Depth)
        {
            var child = _visible[index];
            if (child.Expanded)
            {
                child.Expanded = false; // children of a collapsed folder are shown closed next time
                UpdateChevron(child);
            }

            Remove(child);
        }
    }

    private void Toggle(Node node)
    {
        if (node.Expanded)
        {
            Collapse(node);
        }
        else
        {
            _ = ExpandAsync(node, _loading.Token);
        }
    }

    private void Select(Node node)
    {
        if (_mode != TreeMode.PickFolder || node.IsMessage)
        {
            return;
        }

        if (_selected?.Row is Panel old)
        {
            old.Background = Brushes.Transparent;
        }

        _selected = node;
        if (node.Row is Panel row)
        {
            row.Background = Brush("Ide.MatchBg");
        }

        FolderChosen?.Invoke(node.Path);
    }

    private void Insert(int index, Node node)
    {
        node.Row ??= RowFor(node);
        UpdateTick(node);
        _visible.Insert(index, node);
        _rows.Children.Insert(index, node.Row);
    }

    private void Remove(Node node)
    {
        var index = _visible.IndexOf(node);
        if (index >= 0)
        {
            _visible.RemoveAt(index);
            _rows.Children.RemoveAt(index);
        }
    }

    private void UpdateChevron(Node node)
    {
        if (node.Chevron is { } chevron)
        {
            chevron.Child = Icons.Folding(node.Expanded);
        }
    }

    private void UpdateTick(Node node)
    {
        if (node.Tick is not { } tick || IsExcluded is null)
        {
            return;
        }

        var relative = RelativeOf(node);
        var underExcluded = IsParentExcluded?.Invoke(relative) == true;
        _updatingTicks = true;
        try
        {
            tick.IsEnabled = !underExcluded;
            tick.IsChecked = !underExcluded && !IsExcluded(relative, node.IsDirectory);
        }
        finally
        {
            _updatingTicks = false;
        }

        if (node.Row is { } row)
        {
            row.Opacity = tick.IsChecked == true ? 1 : 0.55;
        }
    }

    private IBrush Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Transparent;

    private Control RowFor(Node node)
    {
        var row = new DockPanel
        {
            Margin = new Thickness(node.Depth * 16, 0, 0, 0),
            Background = Brushes.Transparent,
            Height = 24,
        };
        row.PointerEntered += (_, _) =>
        {
            if (node != _selected)
            {
                row.Background = Brush("Ide.Surface2");
            }
        };
        row.PointerExited += (_, _) =>
        {
            if (node != _selected)
            {
                row.Background = Brushes.Transparent;
            }
        };
        if (node.IsMessage)
        {
            row.Children.Add(new TextBlock { Text = node.Name, Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0) });
            return row;
        }

        var chevron = new Border
        {
            Width = 16,
            Background = Brushes.Transparent,
            Child = node.IsDirectory ? Icons.Folding(false) : null,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = node.IsDirectory ? new Cursor(StandardCursorType.Hand) : null,
        };
        node.Chevron = chevron;
        chevron.PointerPressed += (_, e) =>
        {
            Toggle(node);
            e.Handled = true;
        };
        DockPanel.SetDock(chevron, Dock.Left);
        row.Children.Add(chevron);

        if (_mode == TreeMode.Exclusions)
        {
            var tick = new CheckBox { VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, Margin = new Thickness(0, 0, 4, 0) };
            ToolTip.SetTip(tick, L.T("sftp.tree.tick.tip", "Uncheck so it is not synced"));
            tick.IsCheckedChanged += (_, _) =>
            {
                if (!_updatingTicks && tick.IsEnabled && IsExcluded is not null)
                {
                    var excluded = tick.IsChecked != true;
                    if (excluded != IsExcluded(RelativeOf(node), node.IsDirectory))
                    {
                        ExclusionChanged?.Invoke(RelativeOf(node), node.IsDirectory, excluded);
                    }
                }
            };
            node.Tick = tick;
            DockPanel.SetDock(tick, Dock.Left);
            row.Children.Add(tick);
        }

        var name = new TextBlock
        {
            Text = node.IsDirectory && node.Path != "/" ? node.Name + "/" : node.Name,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (!node.IsDirectory)
        {
            name.Classes.Add("caption");
        }

        row.Children.Add(name);
        row.PointerPressed += (_, e) =>
        {
            if (e.ClickCount == 2 && node.IsDirectory)
            {
                Toggle(node);
            }
            else
            {
                Select(node);
            }

            e.Handled = true;
        };
        return row;
    }
}
