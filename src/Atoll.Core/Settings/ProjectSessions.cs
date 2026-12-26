using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Atoll.Core.Settings;

/// <summary>
/// The open files, panels and window size of every project, in %APPDATA%\Atoll\sessions: a file per folder. A folder
/// is open in one window at most, so nobody else writes its file.
/// </summary>
public sealed class ProjectSessions(string folder)
{
    private const int MaxSessions = 100;

    /// <summary>The settings that are the state of one window: tabs first, then its look.</summary>
    public static IReadOnlySet<string> Names { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(AppSettings.LastFolder), nameof(AppSettings.OpenFiles), nameof(AppSettings.ActiveFile), nameof(AppSettings.SplitFiles),
        nameof(AppSettings.SplitActiveFile), nameof(AppSettings.SplitFocused),
        nameof(AppSettings.Window), nameof(AppSettings.LeftPanel), nameof(AppSettings.RightPanel), nameof(AppSettings.LeftIslandCollapsed),
        nameof(AppSettings.RightIslandCollapsed), nameof(AppSettings.LeftIslandWidth), nameof(AppSettings.RightIslandWidth), nameof(AppSettings.TerminalHeight),
    };

    private string FileOf(string project) => Path.Combine(folder, SharedLock.KeyOf(project) + ".json");

    /// <summary>Keeps the window's state for its project; without one there is nothing to keep it for.</summary>
    public void Save(AppSettings settings)
    {
        if (settings.LastFolder is not { } project)
        {
            return;
        }

        try
        {
            var all = JsonSerializer.SerializeToNode(settings)!.AsObject();
            foreach (var name in all.Select(p => p.Key).Where(k => !Names.Contains(k)).ToList())
            {
                all.Remove(name);
            }

            var file = FileOf(project);
            var isNew = !File.Exists(file);
            SharedJson.WriteWhole(file, all.ToJsonString());
            if (isNew)
            {
                foreach (var old in new DirectoryInfo(folder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxSessions))
                {
                    old.Delete();
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Best effort, as with the settings.
        }
    }

    /// <summary>
    /// Puts the project's state into the settings of this window. A project not seen before starts without files and
    /// with the look the window has.
    /// </summary>
    /// <param name="onlyFiles">The window is on the screen: its size and panels stay.</param>
    /// <returns>Whether the project was known.</returns>
    public bool Load(string? project, AppSettings into, bool onlyFiles = false)
    {
        AppSettings? saved = null;
        if (project is not null)
        {
            try
            {
                var file = FileOf(project);
                saved = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)).Deserialize<AppSettings>() : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                // Damaged: as a new project.
            }
        }

        var files = saved ?? new AppSettings();
        (into.LastFolder, into.OpenFiles, into.ActiveFile) = (project, files.OpenFiles ?? [], files.ActiveFile);
        (into.SplitFiles, into.SplitActiveFile, into.SplitFocused) = (files.SplitFiles ?? [], files.SplitActiveFile, files.SplitFocused);
        if (saved is not null && !onlyFiles)
        {
            (into.Window, into.TerminalHeight) = (saved.Window, saved.TerminalHeight);
            (into.LeftPanel, into.LeftIslandCollapsed, into.LeftIslandWidth) = (saved.LeftPanel, saved.LeftIslandCollapsed, saved.LeftIslandWidth);
            (into.RightPanel, into.RightIslandCollapsed, into.RightIslandWidth) = (saved.RightPanel, saved.RightIslandCollapsed, saved.RightIslandWidth);
        }

        return saved is not null;
    }
}
