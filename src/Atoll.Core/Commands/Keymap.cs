using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Atoll.Core.Commands;

/// <summary>A command the user can run from the palette or a shortcut, with its default shortcuts.</summary>
/// <param name="Conditional">Its shortcut works only at times (pause: while the program runs), otherwise the key goes on.</param>
public sealed record CommandInfo(string Id, string Title, IReadOnlyList<string> DefaultGestures, bool Conditional = false);

/// <summary>
/// Which shortcut runs which command: the defaults of the commands, replaced per command by the user's
/// own (keybindings.json). Gestures are text like "Ctrl+Shift+T", "Ctrl+,", "F12", "Num+".
/// </summary>
public sealed class Keymap
{
    private static readonly string[] ModifierOrder = { "Ctrl", "Shift", "Alt", "Win" };

    private static readonly Dictionary<string, string> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Tab"] = "Tab", ["Enter"] = "Enter", ["Return"] = "Enter", ["Esc"] = "Esc", ["Escape"] = "Esc",
        ["Space"] = "Space", ["Backspace"] = "Backspace", ["Back"] = "Backspace", ["Delete"] = "Delete", ["Del"] = "Delete",
        ["Insert"] = "Insert", ["Home"] = "Home", ["End"] = "End", ["PageUp"] = "PageUp", ["PageDown"] = "PageDown",
        ["Up"] = "Up", ["Down"] = "Down", ["Left"] = "Left", ["Right"] = "Right",
        ["Num+"] = "Num+", ["Num-"] = "Num-", ["Num*"] = "Num*", ["Num/"] = "Num/",
    };

    private readonly List<CommandInfo> _commands;
    private readonly Dictionary<string, List<string>> _overrides;
    private Dictionary<string, List<string>> _gesturesById = new();
    private Dictionary<string, List<string>> _idsByGesture = new();

    public Keymap(IEnumerable<CommandInfo> commands, IReadOnlyDictionary<string, List<string>>? overrides = null)
    {
        _commands = commands.ToList();
        _overrides = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (overrides is not null)
        {
            foreach (var (id, gestures) in overrides)
            {
                _overrides[id] = gestures.Select(Normalize).OfType<string>().Distinct().ToList();
            }
        }

        Rebuild();
    }

    public IReadOnlyList<CommandInfo> Commands => _commands;

    /// <summary>The user's own assignments, by command id (an empty list removes the shortcut).</summary>
    public IReadOnlyDictionary<string, List<string>> Overrides => _overrides;

    /// <summary>
    /// "shift+ctrl+t" → "Ctrl+Shift+T"; null when it is not a shortcut (no key, two keys, unknown modifier).
    /// The plus key itself is written "=" (the key it is on) or "Num+".
    /// </summary>
    public static string? Normalize(string? gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture))
        {
            return null;
        }

        var text = gesture.Trim();
        var parts = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            // A '+' right after "Num" or at the very start of a part is the key, not a separator.
            if (text[i] == '+' && i > start && !text[start..i].Equals("Num", StringComparison.OrdinalIgnoreCase))
            {
                parts.Add(text[start..i].Trim());
                start = i + 1;
            }
        }

        parts.Add(text[start..].Trim());

        var modifiers = new HashSet<string>(StringComparer.Ordinal);
        string? key = null;
        foreach (var part in parts)
        {
            var modifier = part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => "Ctrl",
                "shift" => "Shift",
                "alt" => "Alt",
                "win" or "meta" or "cmd" => "Win",
                _ => null,
            };

            if (modifier is not null)
            {
                modifiers.Add(modifier);
            }
            else if (key is null && KeyToken(part) is { } token)
            {
                key = token;
            }
            else
            {
                return null;
            }
        }

        if (key is null)
        {
            return null;
        }

        return string.Join("+", ModifierOrder.Where(modifiers.Contains).Append(key));
    }

    private static string? KeyToken(string part)
    {
        if (part.Length == 1)
        {
            return char.IsLetter(part[0]) ? part.ToUpperInvariant() : part;
        }

        if (NamedKeys.TryGetValue(part, out var named))
        {
            return named;
        }

        if ((part[0] is 'F' or 'f') && int.TryParse(part[1..], out var f) && f is >= 1 and <= 24)
        {
            return $"F{f}";
        }

        if (part.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && part.Length == 4 && char.IsDigit(part[3]))
        {
            return $"Num{part[3]}";
        }

        return null;
    }

    public IReadOnlyList<string> GesturesOf(string id) =>
        _gesturesById.TryGetValue(id, out var list) ? list : Array.Empty<string>();

    public bool IsCustom(string id) => _overrides.ContainsKey(id);

    /// <summary>The command a gesture runs: the first one registered with it.</summary>
    public string? CommandFor(string gesture) =>
        Normalize(gesture) is { } g && _idsByGesture.TryGetValue(g, out var ids) ? ids[0] : null;

    /// <summary>All commands of a gesture, in the order they are tried: those that work only at times come first.</summary>
    public IReadOnlyList<string> CommandsFor(string gesture) =>
        Normalize(gesture) is { } g && _idsByGesture.TryGetValue(g, out var ids)
            ? ids.OrderByDescending(IsConditional).ToList()
            : Array.Empty<string>();

    private bool IsConditional(string id) => _commands.Exists(c => c.Id == id && c.Conditional);

    /// <summary>Meant so: both have it by default and one of them works only at times (F6: pause, else the next part).</summary>
    private bool SharedByDesign(string a, string b) => !IsCustom(a) && !IsCustom(b) && IsConditional(a) != IsConditional(b);

    /// <summary>Other commands sharing a gesture of <paramref name="id"/>: (gesture, command ids).</summary>
    public IEnumerable<(string Gesture, IReadOnlyList<string> Others)> ConflictsOf(string id) =>
        GesturesOf(id)
            .Select(g => (g, (IReadOnlyList<string>)_idsByGesture[g].Where(other => other != id && !SharedByDesign(id, other)).ToList()))
            .Where(c => c.Item2.Count > 0);

    /// <summary>Gives the command its own shortcuts (replacing the defaults); null puts the defaults back.</summary>
    public void Set(string id, IEnumerable<string>? gestures)
    {
        if (gestures is null)
        {
            _overrides.Remove(id);
        }
        else
        {
            _overrides[id] = gestures.Select(Normalize).OfType<string>().Distinct().ToList();
        }

        Rebuild();
    }

    public void ResetAll()
    {
        _overrides.Clear();
        Rebuild();
    }

    private void Rebuild()
    {
        _gesturesById = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        _idsByGesture = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var command in _commands)
        {
            var gestures = _overrides.TryGetValue(command.Id, out var own)
                ? own
                : command.DefaultGestures.Select(Normalize).OfType<string>().Distinct().ToList();
            _gesturesById[command.Id] = gestures;
            foreach (var g in gestures)
            {
                if (!_idsByGesture.TryGetValue(g, out var ids))
                {
                    _idsByGesture[g] = ids = new List<string>();
                }

                ids.Add(command.Id);
            }
        }
    }

    // ---------- keybindings.json ----------

    /// <summary>{ "commandId": ["Ctrl+Shift+T"], "other": [] } — a broken file gives no overrides.</summary>
    public static Dictionary<string, List<string>> ParseOverrides(string json)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (var property in doc.RootElement.EnumerateObject())
            {
                var list = new List<string>();
                if (property.Value.ValueKind == JsonValueKind.Array)
                {
                    list.AddRange(property.Value.EnumerateArray()
                        .Where(v => v.ValueKind == JsonValueKind.String)
                        .Select(v => v.GetString()!));
                }
                else if (property.Value.ValueKind == JsonValueKind.String)
                {
                    list.Add(property.Value.GetString()!);
                }
                else
                {
                    continue;
                }

                result[property.Name] = list;
            }
        }
        catch (JsonException)
        {
            // keep the defaults
        }

        return result;
    }

    public string SerializeOverrides() =>
        JsonSerializer.Serialize(_overrides.OrderBy(o => o.Key, StringComparer.Ordinal).ToDictionary(o => o.Key, o => o.Value),
            new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    public static Dictionary<string, List<string>> LoadOverrides(string path)
    {
        try
        {
            return File.Exists(path) ? ParseOverrides(File.ReadAllText(path)) : new Dictionary<string, List<string>>();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Dictionary<string, List<string>>();
        }
    }

    public void SaveOverrides(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Atoll.Core.Settings.SharedJson.WriteWhole(path, SerializeOverrides());
    }
}
