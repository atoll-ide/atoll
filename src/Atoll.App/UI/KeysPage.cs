using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Atoll.Core.Commands;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>
/// Settings → Keyboard: every command with its shortcuts, in groups (the IDE's own, then one per plugin). A click on
/// a shortcut waits for a key press and assigns it; conflicts are shown on both commands; own shortcuts can be reset
/// one by one or all at once.
/// </summary>
public sealed partial class KeysPage : UserControl
{
    private readonly Func<Keymap> _keymap;
    private readonly Action _changed;
    private readonly Action<bool> _setRecording;
    private readonly Func<Key, KeyModifiers, string?> _gestureText;
    private readonly Func<string, string?> _pluginOf;
    private readonly TextBox _filter = new() { PlaceholderText = L.T("keysPage.filter", "Find a command or a shortcut"), Classes = { "sideInput" } };
    private readonly StackPanel _list = new();
    private readonly List<(string Name, List<CommandRow> Rows)> _groups = new();
    private readonly HashSet<string> _folded = new(StringComparer.Ordinal);
    private string? _recordingId;
    private TopLevel? _recordingOn;

    /// <param name="pluginOf">The name of the plugin a command belongs to, null for the IDE's own.</param>
    public KeysPage(Func<Keymap> keymap, Action changed, Action<bool> setRecording, Func<Key, KeyModifiers, string?> gestureText, Func<string, string?> pluginOf)
    {
        _keymap = keymap;
        _changed = changed;
        _setRecording = setRecording;
        _gestureText = gestureText;
        _pluginOf = pluginOf;

        var resetAll = SettingsParts.Button(L.T("keysPage.resetAll", "Reset All…"), () => _ = ResetAllAsync());
        ToolTip.SetTip(resetAll, L.T("keysPage.resetAll.tip", "Restore all default shortcuts"));

        var head = SettingsParts.Head(L.T("settings.keys", "Keyboard"),
            L.T("keysPage.intro", "Click a shortcut, then press the new one (Esc — cancel). Your bindings are kept in keybindings.json in the data folder."), resetAll);
        AutomationProperties.SetName(_filter, _filter.PlaceholderText);
        _filter.Margin = new Thickness(0, 10, 0, 0); // stays in sight with the head while the list scrolls
        _filter.TextChanged += (_, _) => ShowFound();
        _filter.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(_filter.Text))
            {
                _filter.Text = "";
                e.Handled = true;
            }
        };
        head.Children.Add(_filter);

        Content = SettingsParts.Page(head, _list);
        DetachedFromVisualTree += (_, _) => StopRecording();
    }

    /// <summary>Puts the cursor into the search field (Ctrl+F).</summary>
    public void FocusSearch()
    {
        _filter.Focus();
        _filter.SelectAll();
    }

    /// <summary>Makes the list again: the commands or their shortcuts changed.</summary>
    public void Refresh()
    {
        var focused = FocusedTag();
        var map = _keymap();
        _groups.Clear();
        _groups.AddRange(map.Commands
            .GroupBy(c => _pluginOf(c.Id) is { } plugin ? (100, plugin) : ((int)CommandGroups.Of(c.Id), GroupName(CommandGroups.Of(c.Id))))
            .OrderBy(g => g.Key.Item1).ThenBy(g => g.Key.Item2, StringComparer.CurrentCulture)
            .Select(g => (g.Key.Item2, g.OrderBy(c => c.Title, StringComparer.CurrentCulture).Select(command =>
            {
                var gestures = map.GesturesOf(command.Id);
                return new CommandRow(command.Title, gestures, Row(map, command, gestures));
            }).ToList())));
        ShowFound();
        RestoreFocus(focused);
    }

    /// <summary>Shows what the search finds and the groups that are not folded. The rows stay the same: this runs at every key.</summary>
    private void ShowFound()
    {
        var filter = _filter.Text?.Trim() ?? "";
        var shown = new List<Control>();
        foreach (var (name, rows) in _groups)
        {
            var found = rows.Where(r => r.Matches(filter)).ToList();
            if (found.Count == 0)
            {
                continue;
            }

            // Searching looks everywhere: a folded group must not hide what was found.
            var open = !_folded.Contains(name) || filter.Length > 0;
            var header = SettingsParts.FoldingHeader(name, found.Count, open);
            header.Margin = new Thickness(-8, shown.Count == 0 ? 0 : 14, 0, 2);
            header.Tag = "group:" + name;
            header.Click += (_, _) =>
            {
                if (!_folded.Remove(name))
                {
                    _folded.Add(name);
                }

                var focused = FocusedTag();
                ShowFound();
                RestoreFocus(focused);
            };
            shown.Add(header);
            if (open)
            {
                shown.AddRange(found.Select(r => r.View));
            }
        }

        if (shown.Count == 0)
        {
            shown.Add(Details.Caption(L.T("keysPage.nothing", "Nothing found")));
        }

        _list.Children.Clear();
        _list.Children.AddRange(shown);
    }

    private sealed record CommandRow(string Title, IReadOnlyList<string> Gestures, Control View)
    {
        public bool Matches(string filter) =>
            filter.Length == 0
            || Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || Gestures.Any(g => g.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }

    private string? FocusedTag() =>
        IsKeyboardFocusWithin && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control { Tag: string tag } ? tag : null;

    private void RestoreFocus(string? tag)
    {
        if (tag is not null)
        {
            this.GetLogicalDescendants().OfType<Control>().FirstOrDefault(c => tag.Equals(c.Tag))?.Focus();
        }
    }

    private static string GroupName(CommandGroup group) => group switch
    {
        CommandGroup.Files => L.T("keysPage.group.files", "Files and tabs"),
        CommandGroup.Editing => L.T("keysPage.group.editing", "Editing"),
        CommandGroup.Navigation => L.T("keysPage.group.navigation", "Search and navigation"),
        CommandGroup.Running => L.T("keysPage.group.running", "Run, debug, terminal"),
        _ => L.T("keysPage.group.window", "Window and settings"),
    };

    /// <summary>The command, its shortcuts (a click changes them), and what else can be done — shown under the pointer or the focus.</summary>
    private Control Row(Keymap map, CommandInfo command, IReadOnlyList<string> gestures)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = command.Title, TextWrapping = TextWrapping.Wrap });
        foreach (var (gesture, others) in map.ConflictsOf(command.Id))
        {
            var names = string.Join(", ", others.Select(id => $"«{map.Commands.FirstOrDefault(c => c.Id == id)?.Title ?? id}»"));
            text.Children.Add(new TextBlock
            {
                Text = L.T("keysPage.conflict", "{0} is also used by {1}", gesture, names),
                TextWrapping = TextWrapping.Wrap,
                Classes = { "error" },
            });
        }

        var recording = _recordingId == command.Id;
        var shortcut = new Button
        {
            Content = recording ? new TextBlock { Text = L.T("keysPage.pressShortcut", "Press a shortcut…"), Classes = { "caption", "accent" } } : Keys(gestures),
            Classes = { "flat", "small" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = 28,
            Tag = "keys:" + command.Id,
        };
        ToolTip.SetTip(shortcut, L.T("keysPage.change", "Change"));
        AutomationProperties.SetName(shortcut, $"{command.Title}: {(gestures.Count == 0 ? "—" : string.Join(", ", gestures))}. {L.T("keysPage.change", "Change")}");
        shortcut.Click += (_, _) =>
        {
            if (recording) StopRecording();
            else StartRecording(command.Id);
        };

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Classes = { "rowActions" }, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        if (map.IsCustom(command.Id))
        {
            actions.Children.Add(IconButton(Icons.Refresh, command.DefaultGestures.Count > 0
                    ? L.T("keysPage.default", "Reset to {0}", string.Join(", ", command.DefaultGestures))
                    : L.T("keysPage.noDefault", "Reset: no shortcut by default"),
                () => Assign(command.Id, null)));
        }

        if (gestures.Count > 0)
        {
            actions.Children.Add(IconButton(Icons.Close, L.T("keysPage.remove", "Remove"), () => Assign(command.Id, [])));
        }

        // The same width in every row: the shortcuts stand in a column.
        var side = new Grid { ColumnDefinitions = new ColumnDefinitions("210,60"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        side.Children.Add(shortcut);
        Grid.SetColumn(actions, 1);
        side.Children.Add(actions);
        var row = new SideBySide(text, side, minMain: 160);
        return new Border { Child = row, Classes = { "pluginRow", "keyRow" }, Padding = new Thickness(8, 2), Margin = new Thickness(-8, 0), MinHeight = 34 };
    }

    /// <summary>"Ctrl+Shift+P" as three keys; several shortcuts one after another.</summary>
    private static Control Keys(IReadOnlyList<string> gestures)
    {
        if (gestures.Count == 0)
        {
            return new TextBlock { Text = "—", Classes = { "caption" } };
        }

        var all = new WrapPanel { ItemSpacing = 12, LineSpacing = 4 };
        foreach (var gesture in gestures)
        {
            var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
            foreach (var key in BetweenKeys().Split(gesture))
            {
                keys.Children.Add(new Border { Classes = { "key" }, Child = new TextBlock { Text = key } });
            }

            all.Children.Add(keys);
        }

        return all;
    }

    /// <summary>The plus between two keys, not the one of "Num+".</summary>
    [GeneratedRegex(@"(?<!Num)\+")]
    private static partial Regex BetweenKeys();

    private static Button IconButton(string icon, string tip, Action click)
    {
        var button = new Button { Content = Icons.View(icon, 12), Classes = { "flat", "small" }, Width = 28, Height = 28, Padding = default, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private async System.Threading.Tasks.Task ResetAllAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window window || await new ConfirmDialog(L.T("keysPage.resetAll.title", "Reset All Shortcuts?"),
                L.T("keysPage.resetAll.text", "Every command gets its default shortcut back; your own ones will be lost."),
                L.T("keysPage.resetAll.button", "Reset"), null).ShowDialog<ConfirmResult>(window) != ConfirmResult.Save)
        {
            return;
        }

        _keymap().ResetAll();
        _changed();
        Refresh();
    }

    private void Assign(string id, string[]? gestures)
    {
        StopRecording();
        _keymap().Set(id, gestures);
        _changed();
        Refresh();
    }

    private void StartRecording(string id)
    {
        StopRecording();
        _recordingOn = TopLevel.GetTopLevel(this);
        if (_recordingOn is null)
        {
            return;
        }

        _recordingId = id;
        _setRecording(true);
        _recordingOn.AddHandler(KeyDownEvent, OnRecordKey, RoutingStrategies.Tunnel);
        Refresh();
    }

    private void StopRecording()
    {
        if (_recordingOn is not null)
        {
            _recordingOn.RemoveHandler(KeyDownEvent, OnRecordKey);
            _recordingOn = null;
        }

        if (_recordingId is not null)
        {
            _recordingId = null;
            _setRecording(false);
            Refresh();
        }
    }

    private void OnRecordKey(object? sender, KeyEventArgs e)
    {
        if (_recordingId is not { } id)
        {
            return;
        }

        e.Handled = true;
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            StopRecording();
            return;
        }

        // A lone Ctrl/Shift/Alt: wait for the key that comes with it.
        if (_gestureText(e.Key, e.KeyModifiers) is { } gesture)
        {
            Assign(id, new[] { gesture });
        }
    }
}
