using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Settings;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// The side panels ("Файлы", "Поиск" and the plugins' ones): an icon in the bar at the window's edge and
/// the content in the island next to it. A panel can live in the left or the right island (the right one
/// exists only while something is there). Clicking the open panel's icon folds its island.
/// </summary>
public partial class MainWindow
{
    private enum Side { Left, Right }

    private const double DefaultLeftWidth = 260;
    private const double DefaultRightWidth = 320;
    private const double IconBarWidth = 40; // Button.activity with the bar's margins (App.axaml)
    private const double MinDraggedWidth = 160;
    private const string FilesPanelId = "core.files";
    private const string SearchPanelId = "core.search";

    private readonly List<SidePanelSlot> _panels = new();
    private SidePanelSlot _filesPanel = null!;
    private SidePanelSlot _searchPanel = null!;
    private double _leftWidth = DefaultLeftWidth;
    private double _rightWidth = DefaultRightWidth;

    /// <summary>The right island was opened by the user last: in a window with room for one it stays.</summary>
    private bool _keepRight;

    private enum SidePanel { Files, Search }

    private void InitSidePanels()
    {
        _leftWidth = _settings.LeftIslandWidth is > 120 and < 1200 ? _settings.LeftIslandWidth : DefaultLeftWidth;
        _rightWidth = _settings.RightIslandWidth is > 120 and < 1200 ? _settings.RightIslandWidth : DefaultRightWidth;

        _filesPanel = AddPanel(new SidePanelOptions
        {
            Id = FilesPanelId, Title = L.T("panels.files", "Files"), Icon = Icons.Files, CreateContent = () => FilesView,
        }, builtIn: true);
        _searchPanel = AddPanel(new SidePanelOptions
        {
            Id = SearchPanelId, Title = L.T("panels.search", "Search"), Icon = Icons.Search, ToolTip = "Ctrl+Shift+F", CreateContent = () => SearchView,
        }, builtIn: true);
        _searchPanel.ShownByUser = () => OpenProjectSearch();

        // Both are in the window from the start: only the panel that opens is seen, whichever it is.
        SearchView.IsVisible = FilesView.IsVisible = false;
        if (_settings.LeftIslandCollapsed)
        {
            SetCollapsed(Side.Left, true);
        }
        else
        {
            ShowPanel(_panels.FirstOrDefault(p => p.Options.Id == _settings.LeftPanel && p.Side == Side.Left) ?? _filesPanel, byUser: false);
        }

        // Remember the widths the user drags the islands to.
        LeftSplitter.DragCompleted += (_, _) => RememberWidth(Side.Left);
        RightSplitter.DragCompleted += (_, _) => RememberWidth(Side.Right);
        BodyGrid.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged)
            {
                LayoutIslands();
            }
        };
    }

    ISidePanel IIdeHost.AddSidePanel(SidePanelOptions options) => AddPanel(options, builtIn: false);

    private SidePanelSlot AddPanel(SidePanelOptions options, bool builtIn)
    {
        var side = _settings.IsPanelOnRight(options.Id, options.DefaultSide == SidePanelSide.Right) ? Side.Right : Side.Left;
        var slot = new SidePanelSlot(this, options, side, builtIn);
        _panels.Add(slot);
        Bar(side).Children.Add(slot.Button);
        UpdateRightIsland();

        // The panel that was open when the IDE was closed comes back (its content is created now).
        if (!builtIn)
        {
            var saved = side == Side.Left ? _settings.LeftPanel : _settings.RightPanel;
            var collapsed = side == Side.Left ? _settings.LeftIslandCollapsed : _settings.RightIslandCollapsed;
            if (saved == options.Id && !collapsed)
            {
                ShowPanel(slot, byUser: false);
            }
        }

        return slot;
    }

    private StackPanel Bar(Side side) => side == Side.Left ? LeftBar : RightBar;

    private Grid Host(Side side) => side == Side.Left ? SideGrid : RightGrid;

    /// <summary>Opens a panel in its island (unfolding it) and hides the others there.</summary>
    /// <param name="byUser">Asked for now, not brought back from the last session: in a narrow window it wins over the other island.</param>
    private void ShowPanel(SidePanelSlot slot, bool byUser = true)
    {
        if (slot.IsDisposed)
        {
            return;
        }

        var side = slot.Side;
        if (slot.Content is null)
        {
            slot.Content = slot.Options.CreateContent();
        }

        var host = Host(side);
        if (slot.Content.Parent is Panel oldParent && !ReferenceEquals(oldParent, host))
        {
            oldParent.Children.Remove(slot.Content);
        }

        if (slot.Content.Parent is null)
        {
            Grid.SetRow(slot.Content, 1);
            host.Children.Add(slot.Content);
        }

        foreach (var panel in _panels.Where(p => p.Side == side))
        {
            panel.SetSelected(ReferenceEquals(panel, slot));
        }

        var title = side == Side.Left ? LeftTitle : RightTitle;
        title.Text = slot.Options.Title.ToUpperInvariant();
        title.IsVisible = slot.Options.ShowTitle && !ReferenceEquals(slot, _filesPanel); // the tree shows the project's name itself

        if (byUser)
        {
            _keepRight = side == Side.Right;
        }

        SetCollapsed(side, false);
        if (!byUser)
        {
            // Brought back at startup: the saved choice stays, its plugin may not have added the panel yet.
        }
        else if (side == Side.Left)
        {
            _settings.LeftPanel = slot.Options.Id;
        }
        else
        {
            _settings.RightPanel = slot.Options.Id;
        }

        slot.Options.Shown?.Invoke();
    }

    /// <summary>A click on an icon: open the panel, or fold the island when it is already open.</summary>
    private void OnPanelIconClick(SidePanelSlot slot)
    {
        if (slot.IsSelected && !IsCollapsed(slot.Side))
        {
            SetCollapsed(slot.Side, true);
            SettingsStore.Save(_settings);
            return;
        }

        if (slot.ShownByUser is { } custom)
        {
            custom();
        }
        else
        {
            ShowPanel(slot);
        }

        SettingsStore.Save(_settings);
    }

    private bool IsCollapsed(Side side) => side == Side.Left ? !LeftIsland.IsVisible : !RightIsland.IsVisible;

    /// <summary>What the user wants: the island open or folded. A window without room may still fold it (<see cref="LayoutIslands"/>).</summary>
    private void SetCollapsed(Side side, bool collapsed)
    {
        if (side == Side.Left)
        {
            _settings.LeftIslandCollapsed = collapsed;
        }
        else
        {
            _settings.RightIslandCollapsed = collapsed;
        }

        LayoutIslands();
    }

    /// <summary>
    /// Gives the islands their widths in the window as it is now: the editor keeps its minimum, an island that
    /// does not fit folds by itself and comes back when the window grows (IslandLayout). The settings keep what the user chose.
    /// </summary>
    private void LayoutIslands()
    {
        var bars = (LeftBar.Children.Count > 0 ? IconBarWidth : 0) + (RightBar.IsVisible ? IconBarWidth : 0);
        // Before the first layout there is no width yet: as in a wide window, SizeChanged corrects it before anything is drawn.
        var available = BodyGrid.Bounds.Width > 0 ? BodyGrid.Bounds.Width - bars : double.PositiveInfinity;
        // An island without an open panel (all moved away, the plugin is off) is not there at all.
        var wantLeft = !_settings.LeftIslandCollapsed && _panels.Any(p => p.Side == Side.Left && p.IsSelected);
        var wantRight = !_settings.RightIslandCollapsed && _panels.Any(p => p.Side == Side.Right && p.IsSelected);
        var minEditor = _groups.Count > 1 ? IslandLayout.MinTwoEditors : IslandLayout.MinEditor;
        var fit = IslandLayout.Fit(available, wantLeft ? _leftWidth : 0, wantRight ? _rightWidth : 0, _keepRight, minEditor);

        var columns = BodyGrid.ColumnDefinitions;
        var rightAppears = fit.Right > 0 && !RightIsland.IsVisible;
        var leftAppears = fit.Left > 0 && !LeftIsland.IsVisible;
        columns[1].Width = new GridLength(fit.Left);
        columns[2].Width = new GridLength(fit.Left > 0 ? IslandLayout.Splitter : 0);
        columns[4].Width = new GridLength(fit.Right > 0 ? IslandLayout.Splitter : 0);
        columns[5].Width = new GridLength(fit.Right);
        // The splitters stop here too.
        columns[1].MinWidth = fit.Left > 0 ? Math.Min(fit.Left, MinDraggedWidth) : 0;
        columns[5].MinWidth = fit.Right > 0 ? Math.Min(fit.Right, MinDraggedWidth) : 0;
        columns[3].MinWidth = double.IsInfinity(available) ? 0
            : Math.Clamp(available - fit.Left - fit.Right - 2 * IslandLayout.Splitter, 0, minEditor);

        LeftIsland.IsVisible = LeftSplitter.IsVisible = fit.Left > 0;
        RightIsland.IsVisible = RightSplitter.IsVisible = fit.Right > 0;
        foreach (var panel in _panels)
        {
            panel.UpdateMark();
            if (panel.IsVisible && (panel.Side == Side.Right ? rightAppears : leftAppears))
            {
                panel.Options.Shown?.Invoke(); // it may have missed changes while folded
            }
        }
    }

    /// <summary>The right bar is there while some panel lives on the right; the island while one is open there.</summary>
    private void UpdateRightIsland()
    {
        var right = _panels.Where(p => p.Side == Side.Right).ToList();
        RightBar.IsVisible = right.Count > 0;
        LayoutIslands(); // the icon bar takes room
    }

    private void MovePanel(SidePanelSlot slot)
    {
        var from = slot.Side;
        var to = from == Side.Left ? Side.Right : Side.Left;
        var wasSelected = slot.IsSelected;

        Bar(from).Children.Remove(slot.Button);
        slot.SetSelected(false);
        slot.Side = to;
        Bar(to).Children.Add(slot.Button);

        _settings.RememberPanelSide(slot.Options.Id, to == Side.Right, slot.Options.DefaultSide == SidePanelSide.Right);

        // The island it left shows another panel of its own, or folds when nothing is left there.
        if (wasSelected)
        {
            var next = _panels.FirstOrDefault(p => p.Side == from && !ReferenceEquals(p, slot));
            if (next is not null)
            {
                ShowPanel(next);
            }
        }

        UpdateRightIsland();
        ShowPanel(slot);
        SettingsStore.Save(_settings);
    }

    /// <summary>Only the dragged island: the other one may be narrower than the user wants because of the window.</summary>
    private void RememberWidth(Side side)
    {
        var columns = BodyGrid.ColumnDefinitions;
        if (side == Side.Left && LeftIsland.IsVisible && columns[1].ActualWidth > 0)
        {
            _leftWidth = _settings.LeftIslandWidth = columns[1].ActualWidth;
        }
        else if (side == Side.Right && RightIsland.IsVisible && columns[5].ActualWidth > 0)
        {
            _rightWidth = _settings.RightIslandWidth = columns[5].ActualWidth;
        }

        SettingsStore.Save(_settings);
    }

    private void RemovePanel(SidePanelSlot slot)
    {
        var wasSelected = slot.IsSelected;
        _panels.Remove(slot);
        Bar(slot.Side).Children.Remove(slot.Button);
        if (slot.Content?.Parent is Panel parent)
        {
            parent.Children.Remove(slot.Content);
        }

        if (wasSelected)
        {
            var next = _panels.FirstOrDefault(p => p.Side == slot.Side);
            if (next is not null)
            {
                ShowPanel(next, byUser: false);
            }
        }

        UpdateRightIsland();
    }

    private void ShowSidePanel(SidePanel panel) => ShowPanel(panel == SidePanel.Files ? _filesPanel : _searchPanel);

    /// <summary>A side panel: its icon button, its content (created on first use) and the island it lives in.</summary>
    private sealed class SidePanelSlot : ISidePanel
    {
        private readonly MainWindow _owner;
        private readonly bool _builtIn;

        public SidePanelSlot(MainWindow owner, SidePanelOptions options, Side side, bool builtIn)
        {
            _owner = owner;
            _builtIn = builtIn;
            Options = options;
            Side = side;
            Button = new Button { Classes = { "activity" }, Content = IconOf(options) };
            ToolTip.SetTip(Button, options.ToolTip is { Length: > 0 } tip ? $"{options.Title} ({tip})" : options.Title);
            ToolTip.SetPlacement(Button, PlacementMode.Right);
            Avalonia.Automation.AutomationProperties.SetName(Button, options.Title); // screen readers, UI tests
            Button.Click += (_, _) => _owner.OnPanelIconClick(this);

            var move = new MenuItem();
            move.Click += (_, _) => _owner.MovePanel(this);
            var fold = new MenuItem { Header = L.T("panels.collapseIsland", "Collapse the Island") };
            fold.Click += (_, _) =>
            {
                _owner.SetCollapsed(Side, true);
                SettingsStore.Save(_owner._settings);
            };
            var menu = new ContextMenu { Items = { move, fold } };
            menu.Opening += (_, _) => move.Header = Side == Side.Left ? L.T("panels.moveRight", "Move to the Right Island") : L.T("panels.moveLeft", "Move to the Left Island");
            Button.ContextMenu = menu;
        }

        public SidePanelOptions Options { get; }
        public Side Side { get; set; }
        public Button Button { get; }
        public Control? Content { get; set; }
        public bool IsSelected { get; private set; }
        public bool IsDisposed { get; private set; }

        /// <summary>Instead of just showing the panel when its icon is clicked ("Поиск" also takes the selected text).</summary>
        public Action? ShownByUser { get; set; }

        /// <summary>Open and its island not folded.</summary>
        public bool IsVisible => IsSelected && !_owner.IsCollapsed(Side);

        public void SetSelected(bool selected)
        {
            IsSelected = selected;
            UpdateMark();
            if (Content is not null)
            {
                Content.IsVisible = selected;
            }
        }

        /// <summary>The icon is lit only while the panel can be seen, not when its island is folded.</summary>
        public void UpdateMark() => Button.Classes.Set("selected", IsVisible);

        public void Show() => _owner.ShowPanel(this);

        public void Dispose()
        {
            if (IsDisposed || _builtIn)
            {
                return;
            }

            IsDisposed = true;
            _owner.RemovePanel(this);
        }

        private static Control IconOf(SidePanelOptions options)
        {
            if (options.Icon is { Length: > 0 } data)
            {
                try
                {
                    return new Viewbox
                    {
                        Width = 18,
                        Height = 18,
                        Child = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data), Width = 24, Height = 24 },
                    };
                }
                catch (FormatException)
                {
                    // a broken path from a plugin: the letter below
                }
            }

            return new TextBlock
            {
                Text = options.Title.Length > 0 ? options.Title[..1].ToUpperInvariant() : "?",
                FontWeight = FontWeight.SemiBold,
                FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
    }
}
