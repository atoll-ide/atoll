using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Input;
using Avalonia.Interactivity;
using Atoll.App.Palette;
using Atoll.Core.Commands;
using Atoll.Core.Settings;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// All commands of the IDE and its plugins in one registry: id, title, default shortcuts, action. The
/// palette lists them; one tunnel key handler on the window runs them (before the editor or a text box
/// sees the key), using the keymap — the defaults with the user's own shortcuts from keybindings.json.
/// </summary>
public partial class MainWindow
{
    private sealed record IdeCommand(string Id, string Title, string[] Defaults, Action Run, Func<bool>? When, bool InPalette);

    private readonly List<IdeCommand> _commands = new();
    private readonly Dictionary<string, IdeCommand> _commandsById = new(StringComparer.Ordinal);
    private Dictionary<string, List<string>> _keyOverrides = new();
    private Keymap? _keymap;

    /// <summary>While the "Клавиши" page records a new shortcut, keys go to it and run nothing.</summary>
    private bool _recordingShortcut;

    private static string KeybindingsPath => Path.Combine(SettingsStore.Folder, "keybindings.json");

    /// <summary>Shortcuts a shell uses itself: while the terminal has focus they go to the shell.</summary>
    private static readonly HashSet<string> ShellOwnedShortcuts = new(StringComparer.Ordinal)
    {
        "Ctrl+W", "Ctrl+S", "Ctrl+O", "Ctrl+Shift+V", "Ctrl+R", "Ctrl+T", "Ctrl+G", "Ctrl+F", "Ctrl+H", "Ctrl+N",
    };

    private Keymap CurrentKeymap => _keymap ??= new Keymap(
        _commands.Select(c => new CommandInfo(c.Id, c.Title, c.Defaults, c.When is not null)), _keyOverrides);

    private void InitCommands()
    {
        _keyOverrides = Keymap.LoadOverrides(KeybindingsPath);
        AddHandler(KeyDownEvent, OnCommandKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// Registers a command. <paramref name="gestures"/>: default shortcuts separated by "|" ("Ctrl+/|Ctrl+Num/"),
    /// or null. <paramref name="when"/>: the shortcut only works (and is otherwise left to the focused
    /// control) while it returns true.
    /// </summary>
    private void Command(string id, string title, string? gestures, Action run, Func<bool>? when = null, bool palette = true)
    {
        var command = new IdeCommand(id, title, gestures?.Split('|', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>(), run, when, palette);
        if (_commandsById.TryGetValue(id, out var old))
        {
            _commands.Remove(old);
        }

        _commands.Add(command);
        _commandsById[id] = command;
        _keymap = null;
    }

    private void RemoveCommand(string id)
    {
        if (_commandsById.Remove(id, out var command))
        {
            _commands.Remove(command);
            _keymap = null;
        }
    }

    /// <summary>The first shortcut of a command, for the palette and menus; null without one.</summary>
    private string? ShortcutOf(string id) => CurrentKeymap.GesturesOf(id).FirstOrDefault();

    private IEnumerable<PaletteItem> RegisteredPaletteCommands() =>
        _commands.Where(c => c.InPalette)
            .Select(c => new PaletteItem(c.Title, null, ShortcutOf(c.Id), CommandIcon, c.Run));

    /// <summary>The name of the plugin that added a command; null for the IDE's own ones.</summary>
    private string? PluginOfCommand(string id) =>
        _plugins.Plugins.FirstOrDefault(p => p.CommandIds.Contains(id))?.Manifest.Name;

    private void OnCommandKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _recordingShortcut || GestureText(e.Key, e.KeyModifiers) is not { } gesture)
        {
            return;
        }

        if (ShellOwnedShortcuts.Contains(gesture) && IsTerminalFocused())
        {
            return;
        }

        foreach (var id in CurrentKeymap.CommandsFor(gesture))
        {
            if (_commandsById.TryGetValue(id, out var command) && command.When?.Invoke() != false)
            {
                e.Handled = true;
                command.Run();
                return;
            }
        }
    }

    /// <summary>Saves the user's shortcuts after a change on the "Клавиши" page.</summary>
    private void SaveKeymap()
    {
        _keyOverrides = CurrentKeymap.Overrides.ToDictionary(o => o.Key, o => o.Value);
        try
        {
            CurrentKeymap.SaveOverrides(KeybindingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = L.T("keys.saveFailed", "Could not save the key bindings: {0}", ex.Message);
        }
    }

    /// <summary>
    /// Shortcut text as a menu shows it. Not KeyGesture.Parse: it does not know "/", "[" or "Num+" and throws, and
    /// the user may give a command any of them.
    /// </summary>
    internal static KeyGesture? MenuGesture(string? shortcut)
    {
        if (shortcut is null || Keymap.Normalize(shortcut) is not { } normal)
        {
            return null;
        }

        var modifiers = KeyModifiers.None;
        foreach (var (name, modifier) in new[] { ("Ctrl+", KeyModifiers.Control), ("Shift+", KeyModifiers.Shift), ("Alt+", KeyModifiers.Alt), ("Win+", KeyModifiers.Meta) })
        {
            if (normal.StartsWith(name, StringComparison.Ordinal))
            {
                modifiers |= modifier;
                normal = normal[name.Length..];
            }
        }

        foreach (var key in Enum.GetValues<Key>())
        {
            if (GestureText(key, KeyModifiers.None) == normal)
            {
                return new KeyGesture(key, modifiers);
            }
        }

        return null;
    }

    /// <summary>A key with modifiers as shortcut text ("Ctrl+Shift+T", "Ctrl+,"); null for a lone modifier.</summary>
    internal static string? GestureText(Key key, KeyModifiers modifiers)
    {
        var token = key switch
        {
            >= Key.A and <= Key.Z => key.ToString(),
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => $"Num{(int)(key - Key.NumPad0)}",
            >= Key.F1 and <= Key.F24 => key.ToString(),
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemQuestion => "/",
            Key.OemTilde => "`",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.OemPlus => "=",
            Key.OemMinus => "-",
            Key.OemSemicolon => ";",
            Key.OemQuotes => "'",
            Key.OemPipe or Key.OemBackslash => "\\",
            Key.Add => "Num+",
            Key.Subtract => "Num-",
            Key.Multiply => "Num*",
            Key.Divide => "Num/",
            Key.Tab => "Tab",
            Key.Enter => "Enter",
            Key.Escape => "Esc",
            Key.Space => "Space",
            Key.Back => "Backspace",
            Key.Delete => "Delete",
            Key.Insert => "Insert",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            _ => null,
        };

        if (token is null)
        {
            return null;
        }

        var parts = new List<string>();
        if (modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(KeyModifiers.Meta)) parts.Add("Win");
        parts.Add(token);
        return string.Join("+", parts);
    }
}
