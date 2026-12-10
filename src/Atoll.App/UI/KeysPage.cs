using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Commands;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>
/// "Настройки → Клавиши": every command with its shortcuts. "Изменить" waits for a key press and assigns
/// it; conflicts are shown on both commands; own shortcuts can be reset one by one or all at once.
/// </summary>
public sealed class KeysPage : UserControl
{
    private readonly Func<Keymap> _keymap;
    private readonly Action _changed;
    private readonly Action<bool> _setRecording;
    private readonly Func<Key, KeyModifiers, string?> _gestureText;
    private readonly TextBox _filter = new() { PlaceholderText = L.T("keysPage.filter", "Find a command or a shortcut"), Classes = { "sideInput" } };
    private readonly StackPanel _list = new() { Spacing = 2 };
    private string? _recordingId;
    private TopLevel? _recordingOn;

    public KeysPage(Func<Keymap> keymap, Action changed, Action<bool> setRecording, Func<Key, KeyModifiers, string?> gestureText)
    {
        _keymap = keymap;
        _changed = changed;
        _setRecording = setRecording;
        _gestureText = gestureText;

        var title = new TextBlock { Text = L.T("keysPage.title", "Keyboard Shortcuts"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6) }.WithFontSize(UiFont.Title);
        var intro = new TextBlock
        {
            Text = L.T("keysPage.intro", "“Change” — then press the new shortcut (Esc — cancel). Your bindings are kept in keybindings.json in the data folder."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        };
        intro.Classes.Add("caption");

        var resetAll = new Button { Content = L.T("keysPage.resetAll", "Reset All") };
        resetAll.Classes.Add("small");
        ToolTip.SetTip(resetAll, L.T("keysPage.resetAll.tip", "Restore all default shortcuts"));
        resetAll.Click += (_, _) =>
        {
            _keymap().ResetAll();
            _changed();
            Refresh();
        };

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(_filter);
        Grid.SetColumn(resetAll, 1);
        resetAll.Margin = new Thickness(8, 0, 0, 0);
        top.Children.Add(resetAll);
        _filter.TextChanged += (_, _) => Refresh();

        var content = new StackPanel { MaxWidth = 760, Margin = new Thickness(28, 22, 28, 28) };
        content.Children.Add(title);
        content.Children.Add(intro);
        content.Children.Add(top);
        content.Children.Add(_list);
        Content = new ScrollViewer { Content = content };

        DetachedFromVisualTree += (_, _) => StopRecording();
    }

    public void Refresh()
    {
        _list.Children.Clear();
        var map = _keymap();
        var filter = _filter.Text?.Trim() ?? "";
        foreach (var command in map.Commands.OrderBy(c => c.Title, StringComparer.CurrentCulture))
        {
            var gestures = map.GesturesOf(command.Id);
            if (filter.Length > 0
                && !command.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                && !gestures.Any(g => g.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            _list.Children.Add(Row(map, command, gestures));
        }
    }

    private Control Row(Keymap map, CommandInfo command, System.Collections.Generic.IReadOnlyList<string> gestures)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = command.Title, TextWrapping = TextWrapping.Wrap });
        foreach (var (gesture, others) in map.ConflictsOf(command.Id))
        {
            var names = string.Join(", ", others.Select(id => $"«{map.Commands.FirstOrDefault(c => c.Id == id)?.Title ?? id}»"));
            var conflict = new TextBlock { Text = L.T("keysPage.conflict", "{0} is also used by {1}", gesture, names), TextWrapping = TextWrapping.Wrap };
            conflict.Classes.Add("error");
            text.Children.Add(conflict);
        }

        var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (_recordingId == command.Id)
        {
            var wait = new TextBlock { Text = L.T("keysPage.pressShortcut", "Press a shortcut…"), VerticalAlignment = VerticalAlignment.Center, Foreground = this.FindResource("Ide.Accent") as IBrush };
            keys.Children.Add(wait);
        }
        else if (gestures.Count == 0)
        {
            var none = new TextBlock { Text = "—", VerticalAlignment = VerticalAlignment.Center };
            none.Classes.Add("caption");
            keys.Children.Add(none);
        }
        else
        {
            foreach (var gesture in gestures)
            {
                var chip = new Border { Padding = new Thickness(7, 2), Child = new TextBlock { Text = gesture, FontFamily = new FontFamily("Cascadia Code,Consolas") } };
                chip.Classes.Add("surface");
                keys.Children.Add(chip);
            }
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(SmallButton(_recordingId == command.Id ? L.T("keysPage.cancel", "Cancel") : L.T("keysPage.change", "Change"), () =>
        {
            if (_recordingId == command.Id) StopRecording();
            else StartRecording(command.Id);
        }));
        if (gestures.Count > 0)
        {
            actions.Children.Add(SmallButton(L.T("keysPage.remove", "Remove"), () => Assign(command.Id, Array.Empty<string>())));
        }

        if (map.IsCustom(command.Id))
        {
            var reset = SmallButton(L.T("keysPage.reset", "Reset"), () => Assign(command.Id, null));
            ToolTip.SetTip(reset, command.DefaultGestures.Count > 0 ? L.T("keysPage.default", "Default: {0}", string.Join(", ", command.DefaultGestures)) : L.T("keysPage.noDefault", "No default shortcut"));
            actions.Children.Add(reset);
        }

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 3, 0, 3), MinHeight = 32 };
        row.Children.Add(text);
        Grid.SetColumn(keys, 1);
        row.Children.Add(keys);
        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        return row;
    }

    private static Button SmallButton(string text, Action click)
    {
        var button = new Button { Content = text };
        button.Classes.Add("small");
        button.Click += (_, _) => click();
        return button;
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
