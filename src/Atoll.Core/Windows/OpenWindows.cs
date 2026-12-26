using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Atoll.Core.Settings;

namespace Atoll.Core.Windows;

/// <summary>A window of the IDE (a process of its own).</summary>
/// <param name="Folder">The open project; null without one.</param>
/// <param name="Backups">The name of its folder with copies of unsaved edits.</param>
public sealed record WindowInfo(string Id, int ProcessId, string? Folder, string? Backups, DateTime ActivatedUtc)
{
    public bool Has(string folder) => Folder is not null && SamePath(Folder, folder);

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Made at compile time: the first use of the serializer costs milliseconds of the start otherwise.</summary>
[System.Text.Json.Serialization.JsonSerializable(typeof(WindowInfo))]
internal sealed partial class WindowJson : System.Text.Json.Serialization.JsonSerializerContext;

/// <summary>
/// The windows that are open now, in %APPDATA%\Atoll\windows: a file about each and a lock file its process holds.
/// A window that closes takes its files away; the files of one that crashed, or that Windows ended by shutting down,
/// stay with a free lock, and the next start opens these projects again.
/// </summary>
public sealed class OpenWindows
{
    private readonly string _folder;
    private FileStream? _lock;

    public OpenWindows(string folder)
    {
        _folder = Path.GetFullPath(folder);
        try
        {
            Directory.CreateDirectory(_folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A data folder that cannot be written: the IDE still starts, without knowing of other windows.
        }
    }

    /// <summary>This window; null before <see cref="Register"/>.</summary>
    public WindowInfo? Mine { get; private set; }

    private string ReopenFile => Path.Combine(_folder, "reopen.list");

    /// <summary>Held by a start while it looks at the windows and decides what to do: two starts at once must not both open a project.</summary>
    public SharedLock? TakeTurn() => SharedLock.Take(_folder, TimeSpan.FromSeconds(10));

    public void Register(string? project)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        try
        {
            _lock = new FileStream(LockOf(id), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // As above.
        }

        Mine = new WindowInfo(id, Environment.ProcessId, project, null, DateTime.UtcNow);
        Write();
    }

    public void Update(Func<WindowInfo, WindowInfo> change)
    {
        if (Mine is { } mine && change(mine) is { } now && now != mine)
        {
            Mine = now;
            Write();
        }
    }

    private void Write()
    {
        try
        {
            SharedJson.WriteWhole(InfoOf(Mine!.Id), JsonSerializer.Serialize(Mine!, WindowJson.Default.WindowInfo));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The others know a little less about this window.
        }
    }

    /// <summary>The window is closing.</summary>
    /// <param name="reopen">true: not by the user (Windows is shutting down): the next start opens it again.</param>
    public void Leave(bool reopen = false)
    {
        if (Mine is not { } mine)
        {
            return;
        }

        Mine = null;
        if (!reopen)
        {
            Delete(InfoOf(mine.Id)); // first: without it the free lock means nothing
        }

        _lock?.Dispose();
        _lock = null;
        if (!reopen)
        {
            Delete(LockOf(mine.Id));
        }
    }

    /// <summary>The other windows, the one used last first.</summary>
    public IReadOnlyList<WindowInfo> Others() => Read().Where(w => w.Alive).Select(w => w.Info).ToList();

    /// <summary>Windows that ended without closing, the one used last first.</summary>
    public IReadOnlyList<WindowInfo> Crashed() => Read().Where(w => !w.Alive).Select(w => w.Info).ToList();

    /// <summary>A crashed window is taken care of.</summary>
    public void Forget(WindowInfo crashed)
    {
        Delete(InfoOf(crashed.Id));
        Delete(LockOf(crashed.Id));
    }

    /// <summary>A class, not a tuple: its code is compiled ahead, and this runs on every start.</summary>
    private sealed record Found(WindowInfo Info, bool Alive);

    private List<Found> Read()
    {
        var result = new List<Found>();
        foreach (var file in Directory.Exists(_folder) ? Directory.GetFiles(_folder, "*.json") : [])
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (JsonSerializer.Deserialize(stream, WindowJson.Default.WindowInfo) is { Id: { Length: > 0 } id } info && id != Mine?.Id && InfoOf(id) == file)
                {
                    result.Add(new Found(info, IsHeld(LockOf(id))));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                // Closing at this moment, or damaged.
            }
        }

        return result.OrderByDescending(w => w.Info.ActivatedUtc).ToList();
    }

    private static bool IsHeld(string file)
    {
        try
        {
            using var probe = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    // ---------- Closing all windows ----------

    /// <summary>All windows are about to close: the next start opens these projects again (null: a window without one).</summary>
    public void Remember(IEnumerable<string?> projects) => SharedJson.WriteWhole(ReopenFile, JsonSerializer.Serialize(projects));

    /// <summary>The projects to open again, once.</summary>
    public IReadOnlyList<string?> TakeRemembered()
    {
        try
        {
            if (!File.Exists(ReopenFile))
            {
                return [];
            }

            var projects = JsonSerializer.Deserialize<List<string?>>(File.ReadAllText(ReopenFile)) ?? [];
            File.Delete(ReopenFile);
            return projects;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private string InfoOf(string id) => Path.Combine(_folder, id + ".json");

    private string LockOf(string id) => Path.Combine(_folder, id + ".lock");

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Without its lock held it counts as gone anyway.
        }
    }
}
