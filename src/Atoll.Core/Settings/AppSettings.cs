using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Atoll.Core.Settings;

/// <summary>Session and window state that survives restarts.</summary>
public sealed class AppSettings
{
    /// <summary>
    /// There was no settings.json: the IDE runs for the first time with this profile, so it shows the
    /// «Чем занимаетесь?» screen. Not saved; a profile that already has settings never sees the screen by itself.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsFirstRun { get; set; }

    public string? LastFolder { get; set; }
    public List<string> OpenFiles { get; set; } = new();
    public string? ActiveFile { get; set; }

    /// <summary>
    /// Files of the right half of the editor, the tail of <see cref="OpenFiles"/> (a file open in both halves is
    /// listed there twice, see <see cref="SplitLayout"/>); empty without a split.
    /// </summary>
    public List<string> SplitFiles { get; set; } = new();

    /// <summary>The file shown in the right half.</summary>
    public string? SplitActiveFile { get; set; }

    /// <summary>The right half had the focus.</summary>
    public bool SplitFocused { get; set; }

    /// <summary>Id of the shell new terminals start with (see ShellDetector).</summary>
    public string? TerminalShell { get; set; }

    /// <summary>Height of the terminal island in pixels.</summary>
    public double TerminalHeight { get; set; } = 260;

    /// <summary>The code editor: font, wrapping, indentation, auto-save ("Настройки → Редактор").</summary>
    public EditorSettings Editor { get; set; } = new();

    /// <summary>Format a file with its language server before saving it.</summary>
    public bool FormatOnSave { get; set; }

    /// <summary>Before a file is saved, the project's linters fix what they can (ESLint, Biome).</summary>
    public bool FixOnSave { get; set; }

    /// <summary>Ids of plugins the user turned off. Plugins not listed here are on.</summary>
    public List<string> DisabledPlugins { get; set; } = new();

    /// <summary>
    /// The UI language ("en", "ru"…), applied at the next start. Null or "auto": Windows' language if a
    /// language pack for it is enabled, else English (see Atoll.Core.Localization.LanguagePacks.Resolve).
    /// </summary>
    public string? Language { get; set; }

    /// <summary>Folders opened before, the most recent first (the project menu in the top bar).</summary>
    public List<string> RecentFolders { get; set; } = new();

    /// <summary>The most folders <see cref="RecentFolders"/> keeps.</summary>
    public const int MaxRecentFolders = 10;

    /// <summary>Puts the folder first in <see cref="RecentFolders"/> (once, whatever the letter case), keeping at most <see cref="MaxRecentFolders"/>.</summary>
    public void RememberFolder(string path)
    {
        var full = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (full.EndsWith(':'))
        {
            full += Path.DirectorySeparatorChar; // "C:\" stays a drive root, "C:" would be the drive's current folder
        }

        if (full.Length == 0)
        {
            return;
        }

        RecentFolders.RemoveAll(p => string.Equals(p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), full, StringComparison.OrdinalIgnoreCase));
        RecentFolders.Insert(0, full);
        if (RecentFolders.Count > MaxRecentFolders)
        {
            RecentFolders.RemoveRange(MaxRecentFolders, RecentFolders.Count - MaxRecentFolders);
        }
    }

    /// <summary>Side panels the user moved to the right island (their ids); the others are on the left.</summary>
    public List<string> RightPanels { get; set; } = new();

    /// <summary>
    /// Folders the user trusts (full paths): their subfolders too. Only in a trusted folder does the IDE run
    /// what the folder could control — git, language servers, runs, the AI agent (docs/SECURITY.md, S3).
    /// </summary>
    public List<string> TrustedFolders { get; set; } = new();

    /// <summary>
    /// The folders known before folder trust existed (recent ones, the last one) were made trusted once,
    /// so nothing changed for them. False in an older settings file.
    /// </summary>
    public bool TrustMigrated { get; set; }

    /// <summary>The path is a trusted folder or inside one.</summary>
    public bool IsTrusted(string path)
    {
        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        foreach (var trusted in TrustedFolders)
        {
            var folder = Path.TrimEndingDirectorySeparator(trusted);
            if (string.Equals(full, folder, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Trusts a folder (and what is below it); a folder already covered by a trusted parent is not added again.</summary>
    public void Trust(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!IsTrusted(full))
        {
            TrustedFolders.Add(full);
        }
    }

    /// <summary>Takes trust away from a folder: the entry itself and every trusted folder inside it.</summary>
    public void Untrust(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        TrustedFolders.RemoveAll(t =>
        {
            var trusted = Path.TrimEndingDirectorySeparator(t);
            return string.Equals(trusted, full, StringComparison.OrdinalIgnoreCase)
                   || trusted.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>Once: the folders the user already worked in before trust existed become trusted.</summary>
    public void MigrateTrust()
    {
        if (TrustMigrated)
        {
            return;
        }

        foreach (var folder in RecentFolders.Append(LastFolder).OfType<string>())
        {
            if (Directory.Exists(folder))
            {
                Trust(folder);
            }
        }

        TrustMigrated = true;
    }

    /// <summary>Panels that open on the right by default which the user moved to the left island (their ids).</summary>
    public List<string> LeftPanels { get; set; } = new();

    /// <summary>The island of a side panel: where the user put it, else its default.</summary>
    public bool IsPanelOnRight(string id, bool rightByDefault) =>
        RightPanels.Contains(id) || (rightByDefault && !LeftPanels.Contains(id));

    /// <summary>The user moved a panel: only a side other than its default is remembered.</summary>
    public void RememberPanelSide(string id, bool right, bool rightByDefault)
    {
        RightPanels.Remove(id);
        LeftPanels.Remove(id);
        if (right != rightByDefault)
        {
            (right ? RightPanels : LeftPanels).Add(id);
        }
    }

    /// <summary>The panel open in the left / right island when the IDE was closed.</summary>
    public string? LeftPanel { get; set; }

    public string? RightPanel { get; set; }

    public bool LeftIslandCollapsed { get; set; }

    public bool RightIslandCollapsed { get; set; }

    /// <summary>Widths of the side islands; 0 — the default.</summary>
    public double LeftIslandWidth { get; set; }

    public double RightIslandWidth { get; set; }

    /// <summary>Where the window was when it was closed; null — the default size in the middle of the screen.</summary>
    public WindowPlacement? Window { get; set; }

    /// <summary>Plugins the user asked not to be offered when a file they handle is opened ("Не предлагать").</summary>
    public List<string> DismissedPluginSuggestions { get; set; } = new();

    /// <summary>
    /// How the window is drawn, applied at the next start: null or "gpu" — the graphics card (ANGLE over DirectX),
    /// "software" — the processor: ~80 MB less memory (the driver's libraries are not loaded). ATOLL_RENDERING wins.
    /// </summary>
    public string? Rendering { get; set; }

    /// <summary>The http proxy ("http://host:port") of the IDE and the processes it starts; null — as the system is set up (Atoll.Core.Network.IdeProxy).</summary>
    public string? Proxy { get; set; }

    /// <summary>Look for a newer Atoll on GitHub once a day (Atoll.Core.Updates.UpdateCheck).</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>When GitHub was last asked about a newer Atoll.</summary>
    public DateTime? LastUpdateCheckUtc { get; set; }

    /// <summary>A version the user chose to skip: not offered again (a newer one is).</summary>
    public string? SkippedVersion { get; set; }

    /// <summary>Where the plugin catalog's index.json is (a web address or a path); null — the project's catalog.</summary>
    public string? PluginCatalogUrl { get; set; }

    /// <summary>
    /// The C++ compiler for projects that do not ask for one: "llvm-mingw" (the free one), "msvc", or null —
    /// the free one when installed, else MSVC (see <see cref="Toolchain.CppCompilers.Effective"/>).
    /// </summary>
    public string? CppCompiler { get; set; }

    /// <summary>
    /// How file tabs with a pane (the Markdown preview) were shown: "Split" or "Pane" per file,
    /// the most recently changed last. Files shown as plain code are not listed.
    /// </summary>
    public List<PaneModeEntry> PaneModes { get; set; } = new();

    /// <summary>Breakpoints by full file path (lines are 1-based).</summary>
    public Dictionary<string, List<Debugging.Breakpoint>> Breakpoints { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Exception filters chosen per debugger type ("debugpy" → ["raised", "uncaught"]); absent: the debugger's defaults.</summary>
    public Dictionary<string, List<string>> ExceptionFilters { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Expressions of the Debug panel's Watch section.</summary>
    public List<string> WatchExpressions { get; set; } = new();

    /// <summary>The most files <see cref="PaneModes"/> remembers; the oldest entries go first.</summary>
    public const int MaxPaneModes = 200;

    public string? GetPaneMode(string path) =>
        PaneModes.LastOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase))?.Mode;

    /// <summary>Remembers the mode of a file; null forgets it (the file is shown as code).</summary>
    public void SetPaneMode(string path, string? mode)
    {
        PaneModes.RemoveAll(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        if (mode is null)
        {
            return;
        }

        PaneModes.Add(new PaneModeEntry { Path = path, Mode = mode });
        if (PaneModes.Count > MaxPaneModes)
        {
            PaneModes.RemoveRange(0, PaneModes.Count - MaxPaneModes);
        }
    }
}

/// <summary>One file in <see cref="AppSettings.PaneModes"/>.</summary>
public sealed class PaneModeEntry
{
    public string Path { get; set; } = "";
    public string Mode { get; set; } = "";
}

/// <summary>
/// Stores <see cref="AppSettings"/> in %APPDATA%\Atoll\settings.json. The file belongs to all windows of the IDE:
/// each writes only its own changes (<see cref="SharedJson"/>) and takes over those of the others. The state of the
/// window itself (<see cref="ProjectSessions.Names"/>) is in the file too — as the window closed last left it, for the
/// next start — but is never taken over by a running one.
/// </summary>
public static class SettingsStore
{
    /// <summary>
    /// %APPDATA%\Atoll, or the folder in the ATOLL_DATA_DIR environment variable (a separate
    /// profile for a test run that must not touch the user's session, settings and servers;
    /// the old name IDE_DATA_DIR is understood too).
    /// </summary>
    [PluginApi]
    public static string Folder { get; } = ResolveFolder(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetEnvironmentVariable("ATOLL_DATA_DIR") is { Length: > 0 } custom ? custom
            : Environment.GetEnvironmentVariable("IDE_DATA_DIR"));

    /// <summary>Name of the data folder before the IDE was named Atoll.</summary>
    public const string LegacyFolderName = "IdeShell";

    /// <summary>
    /// The data folder: <paramref name="custom"/> if given, otherwise appData\Atoll. When that
    /// does not exist yet and appData\IdeShell (an older version) does, the old folder is renamed,
    /// so settings, themes, servers and plugins are kept. If it cannot be renamed (an older IDE
    /// still running holds a file), the old folder is used as it is, and the move is tried next start.
    /// </summary>
    public static string ResolveFolder(string appData, string? custom)
    {
        if (!string.IsNullOrEmpty(custom))
        {
            return Path.GetFullPath(custom);
        }

        var folder = Path.Combine(appData, "Atoll");
        var legacy = Path.Combine(appData, LegacyFolderName);
        if (Directory.Exists(folder) || !Directory.Exists(legacy))
        {
            return folder;
        }

        try
        {
            Directory.Move(legacy, folder);
            return folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return legacy;
        }
    }

    public static string FilePath { get; } = Path.Combine(Folder, "settings.json");

    private static readonly SettingsFile File = new(FilePath);

    /// <inheritdoc cref="SettingsFile.ChangedElsewhere"/>
    public static event Action<IReadOnlySet<string>>? ChangedElsewhere
    {
        add => File.ChangedElsewhere += value;
        remove => File.ChangedElsewhere -= value;
    }

    public static AppSettings Load() => File.Load();

    /// <inheritdoc cref="SettingsFile.Save"/>
    public static void Save(AppSettings settings) => File.Save(settings);

    /// <inheritdoc cref="SettingsFile.Reload"/>
    public static void Reload(AppSettings settings) => File.Reload(settings);
}

/// <summary>A settings file as one window sees it.</summary>
public sealed class SettingsFile(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly SharedJson _shared = new(path);

    /// <summary>Settings another window has changed are in the object now: their names. On the thread that saved or reloaded.</summary>
    public event Action<IReadOnlySet<string>>? ChangedElsewhere;

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(path))
            {
                // What a change is compared with is built from the same text at the first save: not on the way to the window.
                var text = SharedJson.ReadText(path);
                var settings = Clean(JsonSerializer.Deserialize<AppSettings>(text, JsonOptions)) ?? new AppSettings();
                _shared.KnownLater(() => JsonSerializer.SerializeToNode(
                    Clean(JsonSerializer.Deserialize<AppSettings>(text, JsonOptions)) ?? new AppSettings(), JsonOptions));
                settings.MigrateTrust();
                return settings;
            }
        }
        catch (Exception)
        {
            // A broken settings file must never prevent the IDE from starting.
        }

        // A broken file is not a first run: only a missing one is.
        // A new profile has nothing to migrate: every folder is asked about.
        var fresh = new AppSettings { IsFirstRun = !File.Exists(path), TrustMigrated = true };
        _shared.Known = JsonSerializer.SerializeToNode(fresh, JsonOptions);
        return fresh;
    }

    private static AppSettings? Deserialize(JsonNode? node) => Clean(node.Deserialize<AppSettings>(JsonOptions));

    private static AppSettings? Clean(AppSettings? settings)
    {
        if (settings is not null)
        {
            settings.Editor ??= new EditorSettings(); // "Editor": null in a hand-edited file
            settings.Editor.Normalize();
            settings.TrustedFolders ??= new List<string>();
        }

        return settings;
    }

    /// <summary>Writes what this window has changed and takes over what the others have.</summary>
    public void Save(AppSettings settings)
    {
        try
        {
            var mine = JsonSerializer.SerializeToNode(settings, JsonOptions)!;
            var merged = _shared.Save(mine, result => Finish(result, mine));
            TakeOver(settings, mine, merged);
        }
        catch (Exception)
        {
            // Best effort: losing the session is not worth an error dialog. What was not written goes with the next save.
        }
    }

    /// <summary>Another window has written the file: its changes are taken over, this window's unsaved ones stay.</summary>
    public void Reload(AppSettings settings)
    {
        try
        {
            if (_shared.Read() is { } disk)
            {
                var mine = JsonSerializer.SerializeToNode(settings, JsonOptions)!;
                var merged = SharedJson.Merge(_shared.Known, mine, disk)!;
                OrderRecent(merged, mine);
                TakeOver(settings, mine, merged, disk);
            }
        }
        catch (Exception)
        {
            // Being written: the next change of the file comes here again.
        }
    }

    /// <summary>What a merge by entries does not know: the window's own state is the last writer's, the folder opened last is first.</summary>
    private void Finish(JsonNode merged, JsonNode mine)
    {
        foreach (var name in ProjectSessions.Names)
        {
            // Values that are the default are not written: a null in their place would make the whole file unreadable.
            merged.AsObject().Remove(name);
            if (mine.AsObject().TryGetPropertyValue(name, out var value))
            {
                merged[name] = value?.DeepClone();
            }
        }

        OrderRecent(merged, mine);
    }

    private void OrderRecent(JsonNode merged, JsonNode mine)
    {
        const string recent = nameof(AppSettings.RecentFolders);
        if (merged[recent] is JsonArray folders && mine[recent] is JsonArray { Count: > 0 } ours
            && !JsonNode.DeepEquals(ours[0], (_shared.Known?[recent] as JsonArray)?.FirstOrDefault()))
        {
            var first = folders.FirstOrDefault(f => JsonNode.DeepEquals(f, ours[0]));
            folders.Remove(first);
            folders.Insert(0, ours[0]!.DeepClone());
        }

        while (merged[recent] is JsonArray { Count: > AppSettings.MaxRecentFolders } all)
        {
            all.RemoveAt(all.Count - 1);
        }
    }

    private void TakeOver(AppSettings settings, JsonNode mine, JsonNode merged, JsonNode? disk = null)
    {
        var changed = typeof(AppSettings).GetProperties()
            .Where(p => (mine.AsObject().ContainsKey(p.Name) || merged.AsObject().ContainsKey(p.Name)) && p.CanWrite && !ProjectSessions.Names.Contains(p.Name)
                        && !JsonNode.DeepEquals(mine[p.Name], merged[p.Name]))
            .ToList();
        if (changed.Count > 0 && Deserialize(merged) is { } fresh)
        {
            foreach (var property in changed)
            {
                // Pages and panels keep a list or the editor settings: the same object gets the new content.
                var (old, value) = (property.GetValue(settings), property.GetValue(fresh));
                if (old is IList list && value is IList items)
                {
                    list.Clear();
                    foreach (var item in items)
                    {
                        list.Add(item);
                    }
                }
                else if (old is EditorSettings editor && value is EditorSettings other)
                {
                    foreach (var part in typeof(EditorSettings).GetProperties().Where(x => x is { CanWrite: true, CanRead: true } && x.GetMethod!.IsStatic is false))
                    {
                        part.SetValue(editor, part.GetValue(other));
                    }
                }
                else
                {
                    property.SetValue(settings, value);
                }
            }
        }

        // From now on a difference to this is a change made here. After a reload that is the file, not the merged
        // content: what is not saved yet has to stay a difference.
        _shared.Known = disk is null ? JsonSerializer.SerializeToNode(settings, JsonOptions) : JsonSerializer.SerializeToNode(Deserialize(disk), JsonOptions);
        if (changed.Count > 0)
        {
            ChangedElsewhere?.Invoke(changed.Select(p => p.Name).ToHashSet());
        }
    }
}
