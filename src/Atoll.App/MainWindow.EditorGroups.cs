using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Atoll.App.Editor;
using Atoll.App.UI;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// The halves of the editor area (<see cref="EditorGroup"/>): the first one always, the second one after a
/// split. The window's code works with "the" tab strip, editor and pane — those of the focused half, through
/// the properties below. A click or the keyboard focus in a half makes it the focused one.
/// </summary>
public partial class MainWindow
{
    private const double GroupSplitterWidth = 4; // as between the other islands

    private readonly List<EditorGroup> _groups = new();

    /// <summary>The focused half.</summary>
    private EditorGroup _group = null!;

    // ---------- The focused half's state and parts ----------

    private EditorTab? _active { get => _group.Active; set => _group.Active = value; }
    private EditorPaneHandle? _shownPane { get => _group.ShownPane; set => _group.ShownPane = value; }
    private GridLength _splitCodeWidth { get => _group.SplitCodeWidth; set => _group.SplitCodeWidth = value; }
    private GridLength _splitPaneWidth { get => _group.SplitPaneWidth; set => _group.SplitPaneWidth = value; }
    private bool _layoutIsSplit { get => _group.LayoutIsSplit; set => _group.LayoutIsSplit = value; }
    private EditorTab? _restoringScroll { get => _group.RestoringScroll; set => _group.RestoringScroll = value; }

    private ScrollViewer TabScroll => _group.Ui.TabScroll;
    private ItemsControl TabStrip => _group.Ui.TabStrip;
    private StackPanel PaneModeBar => _group.Ui.PaneModeBar;
    private ToggleButton PaneModeCode => _group.Ui.PaneModeCode;
    private ToggleButton PaneModeSplit => _group.Ui.PaneModeSplit;
    private ToggleButton PaneModePane => _group.Ui.PaneModePane;
    private StackPanel Breadcrumbs => _group.Ui.Breadcrumbs;
    private StackPanel WelcomePanel => _group.Ui.WelcomePanel;
    private Grid CodeGrid => _group.Ui.CodeGrid;
    private GridSplitter PaneSplitter => _group.Ui.PaneSplitter;
    private Border PaneHost => _group.Ui.PaneHost;
    private ContentControl PaneContent => _group.Ui.PaneContent;
    private ContentControl SettingsHost => _group.Ui.SettingsHost;
    private ContentControl ViewHost => _group.Ui.ViewHost;

    // ---------- Groups ----------

    private EditorGroup CreateGroup(EditorGroupView ui)
    {
        var group = new EditorGroup(ui, CreateEditorView(ui.Editor, ui.Overlay));
        ui.TabStrip.ItemsSource = group.Tabs;
        ui.TabPointerPressed += (sender, e) => OnTabPointerPressed(sender, e);
        ui.TabInvoked += (sender, _) =>
        {
            if ((sender as Control)?.DataContext is EditorTab tab)
            {
                Activate(tab);
            }
        };
        ui.Editor.ContextRequested += OnEditorContextRequested;
        ui.TabCloseClick += (sender, e) => OnTabCloseClick(sender, e);
        ui.PaneModeClick += (sender, e) => OnPaneModeClick(sender, e);
        // Tunnel: the wheel reaches us before the scroll presenter inside, which only scrolls sideways
        // for a horizontal swipe.
        ui.TabScroll.AddHandler(PointerWheelChangedEvent, OnTabStripWheel, RoutingStrategies.Tunnel);

        ui.TabScroll.SizeChanged += (_, _) => ScrollTabIntoView(ui.TabStrip, group.Active);
        ui.TabScroll.ScrollChanged += (_, _) => ui.UpdateTabListButton();
        ui.TabListClick += (_, _) => ShowTabList(group);
        if (group.View.Minimap is { Parent: Control codeHost })
        {
            codeHost.SizeChanged += (_, _) => InGroup(group, UpdateMinimap);
        }

        // A click anywhere in the half (before the editor or a tab handles it) or the keyboard focus moving
        // into it makes it the focused half.
        ui.AddHandler(PointerPressedEvent, (_, _) => FocusGroup(group), RoutingStrategies.Tunnel, handledEventsToo: true);
        ui.AddHandler(GotFocusEvent, (_, _) => FocusGroup(group), RoutingStrategies.Bubble, handledEventsToo: true);
        return group;
    }

    /// <summary>The first half and the parts the window has one of (the strips above the editor, the find bar).</summary>
    private void InitEditorGroups()
    {
        _group = CreateGroup(PrimaryGroup);
        _groups.Add(_group);
        MovePart(BannerHost, PrimaryGroup.BannerSlot);
        MovePart(FindBar, PrimaryGroup.CodeGrid);
        GroupSplitter.Width = GroupSplitterWidth;
    }

    /// <summary>All tabs of a half in a menu: for the ones that do not fit in the strip.</summary>
    private void ShowTabList(EditorGroup group)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var tab in group.Tabs)
        {
            var item = new MenuItem
            {
                Header = new TextBlock { Text = tab.IsDirty ? tab.Title + " •" : tab.Title }, // a text block: "_" in a name is not an access key
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = ReferenceEquals(tab, group.Active),
            };
            AutomationProperties.SetName(item, tab.Title); // the header is a control, a screen reader does not see its text
            ToolTip.SetTip(item, tab.ToolTip);
            item.Click += (_, _) => Activate(tab);
            menu.Items.Add(item);
        }

        menu.ShowAt(group.Ui.TabListButton);
    }

    private static void MovePart(Control part, Panel target)
    {
        if (ReferenceEquals(part.Parent, target))
        {
            return;
        }

        (part.Parent as Panel)?.Children.Remove(part);
        target.Children.Add(part);
    }

    /// <summary>
    /// Runs window code for another half as if it were the focused one (applying the theme or the editor
    /// settings to every editor). Synchronous code only: nothing may await inside.
    /// </summary>
    private void InGroup(EditorGroup group, Action action)
    {
        var focused = _group;
        _group = group;
        try
        {
            action();
        }
        finally
        {
            _group = focused;
        }
    }

    private void ForEachGroup(Action action)
    {
        foreach (var group in _groups.ToList())
        {
            InGroup(group, action);
        }
    }

    /// <summary>
    /// Makes a half the focused one: the status bar, the title, the find bar, the file plugins see as active
    /// and the breadcrumbs follow it. Its editor keeps its document, caret and folding.
    /// </summary>
    private void FocusGroup(EditorGroup group)
    {
        if (ReferenceEquals(group, _group) || !_groups.Contains(group))
        {
            return;
        }

        _codeCompletion.Reset();
        HideCodePopups();
        HideBulb();
        var findOpen = FindBar.IsVisible;
        if (findOpen)
        {
            ClearFindHighlights();
        }

        _group = group;
        MovePart(FindBar, group.Ui.CodeGrid);
        _editorService.SetActive(_active?.EditorDocument);
        UpdateView();
        if (findOpen && FindBar.IsVisible)
        {
            RecomputeMatches(moveToNearest: false);
        }

        _breadcrumbKey = "";
        UpdateBreadcrumbs();
        UpdateGroupMarks();
        if (_active is { Kind: TabKind.File, Twin: not null })
        {
            // Edited in the other half meanwhile: this half's folding was not recomputed.
            _ = RefreshDocumentInfoAsync();
        }
    }

    /// <summary>The second half, made on the first split; its editor gets the same settings, theme and languages.</summary>
    private EditorGroup EnsureSecondGroup()
    {
        if (_groups.Count > 1)
        {
            return _groups[1];
        }

        var ui = new EditorGroupView();
        Grid.SetColumn(ui, 2);
        GroupsGrid.Children.Add(ui);
        var group = CreateGroup(ui);
        _groups.Add(group);
        LayoutIslands(); // two halves need more room
        LayoutGroups();

        InGroup(group, () =>
        {
            WireEditorView(group);
            ApplyEditorSettingsToView();
            ApplyEditorBrushes();
            _highlighter.SetLanguages(_languages);
            _highlighter.SetTheme(Atoll.App.Theme.HighContrast.Current(Avalonia.Application.Current?.PlatformSettings) ?? _themePanel.Colors);
            UpdateView();
        });
        return group;
    }

    /// <summary>Columns of the halves: one fills the area; two share it, with the splitter between them.</summary>
    private void LayoutGroups()
    {
        var columns = GroupsGrid.ColumnDefinitions;
        var star = new GridLength(1, GridUnitType.Star);
        if (_groups.Count > 1)
        {
            columns[0].Width = star;
            columns[1].Width = new GridLength(GroupSplitterWidth);
            columns[2].Width = star;
            GroupSplitter.IsVisible = true;
        }
        else
        {
            columns[0].Width = star;
            columns[1].Width = new GridLength(0);
            columns[2].Width = new GridLength(0);
            GroupSplitter.IsVisible = false;
        }

        UpdateGroupMarks();
    }

    /// <summary>With two halves, the focused one's active tab is marked; the other's is dimmed.</summary>
    private void UpdateGroupMarks()
    {
        foreach (var group in _groups)
        {
            group.Ui.Classes.Set("focusedGroup", _groups.Count > 1 && ReferenceEquals(group, _group));
            group.Ui.Classes.Set("otherGroup", _groups.Count > 1 && !ReferenceEquals(group, _group));
        }
    }

    /// <summary>
    /// A half has no tabs left: the second one goes away; when the first one empties, the second takes its place.
    /// </summary>
    private void RemoveGroupIfEmpty(EditorGroup group)
    {
        if (group.Tabs.Count > 0 || _groups.Count < 2)
        {
            return;
        }

        var other = _groups.First(g => !ReferenceEquals(g, group));
        if (ReferenceEquals(group, _groups[0]))
        {
            // The first half keeps its place (the strips above the editor live there): the tabs of the
            // second come over as they are, and the one shown there is shown here.
            var shown = other.Active;
            if (shown is not null)
            {
                StorePosition(shown);
            }

            foreach (var tab in other.Tabs.ToList())
            {
                other.Tabs.Remove(tab);
                tab.IsActive = false;
                tab.Group = group; // no twins among them: their other half is this empty one
                group.Tabs.Add(tab);
            }

            other.Active = null;
            InGroup(other, () => ShowNothing());
            if ((shown ?? group.Tabs.FirstOrDefault()) is { } show)
            {
                InGroup(group, () => Activate(show));
            }

            group = other;
        }

        if (ReferenceEquals(_group, group))
        {
            _group = _groups[0];
        }

        _groups.Remove(group);
        LayoutIslands();
        group.View.Completion.Reset();
        GroupsGrid.Children.Remove(group.Ui);
        LayoutGroups();
        FocusGroupAfterRemove();
    }

    private void ClearFindHighlights()
    {
        _findRenderer.Matches.Clear();
        _findRenderer.Current = -1;
        Editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Selection);
    }

    private void FocusGroupAfterRemove()
    {
        var group = _groups[0];
        _group = group;
        MovePart(FindBar, group.Ui.CodeGrid);
        _editorService.SetActive(_active?.EditorDocument);
        UpdateView();
        _breadcrumbKey = "";
        UpdateBreadcrumbs();
        if (_active is { HasEditor: true })
        {
            Editor.Focus();
        }
    }

    // ---------- Tabs between the halves ----------

    /// <summary>A new tab goes into the focused half, after its active tab... at the end, as before the split.</summary>
    private void AddTab(EditorTab tab, EditorGroup? group = null, int index = -1)
    {
        group ??= _group;
        tab.Group = group;
        _tabs.Add(tab);
        InsertInto(group, tab, index);
    }

    private static void InsertInto(EditorGroup group, EditorTab tab, int index)
    {
        if (index < 0 || index > group.Tabs.Count)
        {
            group.Tabs.Add(tab);
        }
        else
        {
            group.Tabs.Insert(index, tab);
        }
    }

    /// <summary>Takes a tab out of its half (the tab stays open): the half shows its neighbour, or nothing.</summary>
    private void DetachTab(EditorTab tab)
    {
        if (tab.Group is not { } group)
        {
            return;
        }

        var index = group.Tabs.IndexOf(tab);
        group.Tabs.Remove(tab);
        tab.IsActive = false;
        if (!ReferenceEquals(group.Active, tab))
        {
            return;
        }

        StorePosition(tab);
        InGroup(group, () =>
        {
            _active = null;
            if (group.Tabs.Count > 0)
            {
                Activate(group.Tabs[Math.Clamp(index, 0, group.Tabs.Count - 1)]);
            }
            else
            {
                ShowNothing();
            }
        });
    }

    /// <summary>The half shows no tab: an empty document in its editor, the welcome text.</summary>
    private void ShowNothing()
    {
        _active = null;
        UninstallFolding();
        ShowGutterOf(null);
        _view.Diagnostics.Show(null);
        Editor.Document = new AvaloniaEdit.Document.TextDocument();
        _highlighter.Apply(null);
        UpdateView();
    }

    /// <summary>The caret and scroll position of a tab shown in its half, kept in the tab.</summary>
    private static void StorePosition(EditorTab tab)
    {
        if (tab is { HasEditor: true, Group: { } group } && ReferenceEquals(group.Active, tab)
            && ReferenceEquals(group.View.Editor.Document, tab.Document))
        {
            tab.CaretOffset = group.View.Editor.CaretOffset;
            tab.ScrollOffset = (group.View.Editor.HorizontalOffset, group.View.Editor.VerticalOffset);
        }
    }

    /// <summary>The tab of an open file: the focused half's if it is open there, otherwise the other one.</summary>
    private EditorTab? FileTab(string path)
    {
        EditorTab? found = null;
        foreach (var tab in _tabs)
        {
            if (tab.Kind == TabKind.File && string.Equals(tab.FilePath, path, StringComparison.OrdinalIgnoreCase))
            {
                if (ReferenceEquals(tab.Group, _group))
                {
                    return tab;
                }

                found ??= tab;
            }
        }

        return found;
    }

    /// <summary>One tab per open file: a file open in both halves is saved, searched and asked about once.</summary>
    private static IEnumerable<EditorTab> OnePerFile(IEnumerable<EditorTab> tabs) =>
        tabs.DistinctBy(t => (object?)t.Document ?? t);

    /// <summary>The unsaved state of a file, on every tab that shows it.</summary>
    private void SetDirty(AvaloniaEdit.Document.TextDocument document, bool dirty)
    {
        foreach (var tab in _tabs)
        {
            if (ReferenceEquals(tab.Document, document))
            {
                tab.IsDirty = dirty;
                if (!dirty)
                {
                    ForgetConversion(tab, written: false);
                }
            }
        }

        OnDirtyChanged(document, dirty);
    }

    /// <summary>
    /// Where the caret of a file is, for plugins: in the focused half's editor if it shows the file, then in the
    /// other half's, then where a tab of it remembers it.
    /// </summary>
    /// <summary>The selection (start, length) of a document where it is shown, the focused half first; else an empty one at its caret.</summary>
    private (int, int) SelectionOf(AvaloniaEdit.Document.TextDocument document)
    {
        foreach (var group in new[] { _group }.Concat(_groups))
        {
            if (group.Active is { } active && ReferenceEquals(active.Document, document) && ReferenceEquals(group.View.Editor.Document, document))
            {
                var editor = group.View.Editor;
                return (editor.SelectionStart, editor.SelectionLength);
            }
        }

        return (CaretOf(document), 0);
    }

    private int CaretOf(AvaloniaEdit.Document.TextDocument document)
    {
        static bool Shows(EditorGroup group, AvaloniaEdit.Document.TextDocument document) =>
            group.Active is { } active && ReferenceEquals(active.Document, document)
            && ReferenceEquals(group.View.Editor.Document, document);

        if (Shows(_group, document))
        {
            return _group.View.Editor.CaretOffset;
        }

        foreach (var group in _groups)
        {
            if (Shows(group, document))
            {
                return group.View.Editor.CaretOffset;
            }
        }

        return _tabs.FirstOrDefault(t => ReferenceEquals(t.Document, document))?.CaretOffset ?? 0;
    }

    /// <summary>
    /// Shows a file tab's file in a half too (Ctrl+drag, "Открыть в другой половине"): a twin tab there with the
    /// same document, at the same place. If the file is already open there, that tab is shown.
    /// Other tabs (settings, views, diffs) cannot be in two places: they move.
    /// </summary>
    private void OpenInGroup(EditorTab tab, EditorGroup target, int index = -1)
    {
        if (tab.Kind != TabKind.File || ReferenceEquals(tab.Group, target))
        {
            MoveTabToGroup(tab, target, activate: true, index);
            return;
        }

        if (tab.Twin is { } existing)
        {
            MoveTabToGroup(existing, target, activate: true, index); // only two halves: it is there
            return;
        }

        StorePosition(tab);
        var twin = tab.CreateTwin();
        AddTab(twin, target, index);
        Activate(twin);
        SaveSession();
    }

    /// <summary>Moves a tab into a half at a place in its strip (-1: the end) and shows it there.</summary>
    /// <param name="removeEmptySource">false while several tabs move and the half they leave is about to get new ones.</param>
    private void MoveTabToGroup(EditorTab tab, EditorGroup target, bool activate = true, int index = -1, bool removeEmptySource = true)
    {
        if (tab.Twin is { } twin && ReferenceEquals(twin.Group, target))
        {
            // Onto the half where the file is open already: this tab goes away, the one there is shown.
            // In this order: the half left behind shows its neighbour without taking the focus at the end,
            // and if it empties, the halves merge (the twin's half may then be another object).
            RemoveTab(tab);
            if (twin.Group is { } now)
            {
                MoveTabToGroup(twin, now, activate, ReferenceEquals(now, target) ? index : -1);
            }

            return;
        }

        if (ReferenceEquals(tab.Group, target))
        {
            var from = target.Tabs.IndexOf(tab);
            if (index >= 0 && from >= 0 && index != from)
            {
                target.Tabs.Move(from, Math.Clamp(index > from ? index - 1 : index, 0, target.Tabs.Count - 1));
            }

            if (activate)
            {
                Activate(tab);
            }

            return;
        }

        var source = tab.Group;
        DetachTab(tab);
        tab.Group = target;
        InsertInto(target, tab, index);
        if (activate)
        {
            Activate(tab);
        }

        if (source is not null && removeEmptySource)
        {
            RemoveGroupIfEmpty(source);
        }

        SaveSession();
    }

    /// <summary>
    /// Ctrl+\: the active file also in the other half (made on the right if there is only one). A tab that
    /// cannot be in two places (settings, a view) moves there instead.
    /// </summary>
    private void SplitRight()
    {
        if (_active is not { } tab)
        {
            StatusText.Text = L.T("split.nothing", "Nothing to split: open a file");
            return;
        }

        if (tab.Kind == TabKind.File)
        {
            OpenInOtherGroup(tab);
        }
        else
        {
            MoveToOtherGroup(tab);
        }
    }

    /// <summary>"Открыть в другой половине": the file is shown in both halves.</summary>
    private void OpenInOtherGroup(EditorTab tab)
    {
        var target = _groups.FirstOrDefault(g => !ReferenceEquals(g, tab.Group)) ?? EnsureSecondGroup();
        OpenInGroup(tab, target);
    }

    /// <summary>"Перенести в другую половину": the tab moves (the second half is made on the right if needed).</summary>
    private void MoveToOtherGroup(EditorTab tab)
    {
        if (_groups.Count < 2 && (tab.Group?.Tabs.Count ?? 0) < 2)
        {
            StatusText.Text = tab.Kind == TabKind.File
                ? L.T("split.nowhere.twin", "Nowhere to move: there are no other tabs · Ctrl+\\ opens this file on the right too")
                : L.T("split.nowhere", "Nowhere to move: there are no other tabs");
            return;
        }

        var target = _groups.FirstOrDefault(g => !ReferenceEquals(g, tab.Group)) ?? EnsureSecondGroup();
        MoveTabToGroup(tab, target);
    }

    private void FocusGroupAt(int index)
    {
        if (index < _groups.Count)
        {
            FocusGroup(_groups[index]);
            if (_active is { HasEditor: true })
            {
                Editor.Focus();
            }
        }
    }

    private void InitGroupCommands()
    {
        Command("editor.splitRight", L.T("command.editor.splitRight", "Split Editor: This File on the Right Too"), "Ctrl+\\", SplitRight);
        Command("editor.moveToOtherGroup", L.T("command.editor.moveToOtherGroup", "Move Tab to the Other Half"), null, () =>
        {
            if (_active is { } tab) MoveToOtherGroup(tab);
        });
        Command("editor.focusFirstGroup", L.T("command.editor.focusFirstGroup", "Go to the Left Half of the Editor"), "Ctrl+1", () => FocusGroupAt(0));
        Command("editor.focusSecondGroup", L.T("command.editor.focusSecondGroup", "Go to the Right Half of the Editor"), "Ctrl+2", () => FocusGroupAt(1));
    }
}
