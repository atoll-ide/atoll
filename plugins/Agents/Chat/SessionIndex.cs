using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AgentsPlugin.Acp;

namespace AgentsPlugin.Chat;

/// <summary>
/// The IDE's own list of an agent's conversations, for agents that can load a past session but do not list them
/// (no session/list): the session, its folder, a title from the first message, the last activity. One JSON file
/// per agent in the plugin's data folder; at most <see cref="Limit"/> entries, the oldest go first.
/// </summary>
public sealed class SessionIndex
{
    public const int Limit = 200;

    private readonly string _file;

    public SessionIndex(string file) => _file = file;

    private sealed record Entry(string SessionId, string Folder, string? Title, DateTimeOffset UpdatedAt);

    /// <summary>The conversations in <paramref name="folder"/>, newest first.</summary>
    public IReadOnlyList<SessionSummary> For(string folder) =>
        Load().Where(e => SameFolder(e.Folder, folder))
            .OrderByDescending(e => e.UpdatedAt)
            .Select(e => new SessionSummary(e.SessionId, e.Title, e.UpdatedAt))
            .ToList();

    /// <summary>A message was sent in the session: it moves to the top; the first message gives its title.</summary>
    public void Touch(string sessionId, string folder, string message, DateTimeOffset now)
    {
        var entries = Load();
        var old = entries.FirstOrDefault(e => e.SessionId == sessionId);
        entries.RemoveAll(e => e.SessionId == sessionId);
        entries.Add(new Entry(sessionId, folder, old?.Title ?? TitleOf(message), now));
        Save(entries.OrderByDescending(e => e.UpdatedAt).Take(Limit).ToList());
    }

    public void Remove(string sessionId)
    {
        var entries = Load();
        if (entries.RemoveAll(e => e.SessionId == sessionId) > 0)
        {
            Save(entries);
        }
    }

    /// <summary>The first line of the first message, shortened: what the conversation was about.</summary>
    public static string? TitleOf(string message)
    {
        var line = message.Trim().Split('\n')[0].Trim();
        return line.Length == 0 ? null : line.Length <= 80 ? line : line[..77].TrimEnd() + "…";
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private List<Entry> Load()
    {
        try
        {
            return File.Exists(_file) ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(_file)) ?? [] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private void Save(List<Entry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(entries));
        File.Move(temp, _file, overwrite: true);
    }
}
