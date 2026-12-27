using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Atoll.Core.Windows;

/// <summary>What a start of the program was asked for.</summary>
public sealed record StartRequest(IReadOnlyList<string> Folders, IReadOnlyList<string> Files, bool NewWindow = false, string? Backups = null);

/// <summary>One more window to start: a project and the unsaved edits it left in a crash.</summary>
public sealed record WindowToStart(string? Folder, string? Backups = null);

/// <summary>
/// What a start does: becomes a window (<see cref="Opens"/>), hands paths to windows that are open
/// (<see cref="Send"/>; without paths: only shows it), starts more windows (<see cref="Start"/>).
/// </summary>
public sealed record StartPlan
{
    public bool Opens { get; init; }

    /// <summary>The project of the new window; null: see <see cref="AsLastTime"/>.</summary>
    public string? Folder { get; init; }

    /// <summary>Without a folder: the window that was closed last comes back. Otherwise an empty window.</summary>
    public bool AsLastTime { get; init; }

    public IReadOnlyList<string> Files { get; init; } = [];

    public IReadOnlyList<(WindowInfo Window, IReadOnlyList<string> Paths)> Send { get; init; } = [];

    public IReadOnlyList<WindowToStart> Start { get; init; } = [];

    /// <summary>The first window: it also brings back unsaved edits nobody else takes.</summary>
    public bool IsFirst { get; init; }

    /// <summary>Unsaved edits of crashed windows this window restores.</summary>
    public IReadOnlyList<string> Backups { get; init; } = [];

    /// <summary>Crashed windows this start takes care of.</summary>
    public IReadOnlyList<WindowInfo> Settled { get; init; } = [];

    /// <param name="open">Windows open now, the one used last first.</param>
    /// <param name="crashed">Windows that ended without closing.</param>
    /// <param name="remembered">Projects of the windows that were closed together.</param>
    public static StartPlan Decide(StartRequest request, IReadOnlyList<WindowInfo> open, IReadOnlyList<WindowInfo> crashed,
        IReadOnlyList<string?> remembered, Func<string, bool> exists)
    {
        var folders = request.Folders.Distinct(PathComparer.Instance).ToList();
        return open.Count == 0 ? First(request, folders, crashed, remembered, exists) : OneMore(request, folders, open, crashed);
    }

    private static StartPlan First(StartRequest request, List<string> folders, IReadOnlyList<WindowInfo> crashed,
        IReadOnlyList<string?> remembered, Func<string, bool> exists)
    {
        // Asked for a folder: that one, not all that were open last time. But a crash is always made good.
        var asked = folders.Count > 0 || request.NewWindow;
        var projects = folders.Cast<string?>()
            .Concat(asked ? [] : remembered)
            .Concat(crashed.Select(w => w.Folder))
            .OfType<string>()
            .Where(f => folders.Contains(f) || exists(f))
            .Distinct(PathComparer.Instance)
            .ToList();
        // The window that closed all the others had no project: it is the one the settings remember.
        var lastHadNone = !asked && remembered.Count > 0 && remembered[0] is null;
        var own = lastHadNone || (asked && folders.Count == 0) ? null : projects.FirstOrDefault();
        return new StartPlan
        {
            Opens = true,
            IsFirst = true,
            Folder = own,
            AsLastTime = !asked && own is null,
            Files = request.Files,
            Start = projects.Where(p => p != own)
                .Select(p => new WindowToStart(p, crashed.FirstOrDefault(w => w.Has(p))?.Backups)).ToList(),
            Backups = request.Backups is { } given ? [given] : [],
            Settled = crashed,
        };
    }

    private static StartPlan OneMore(StartRequest request, List<string> folders, IReadOnlyList<WindowInfo> open, IReadOnlyList<WindowInfo> crashed)
    {
        // The shortcut after one of the windows crashed: that one is what is missing.
        if (folders.Count == 0 && request is { Files.Count: 0, NewWindow: false } && crashed.Count > 0
            && !open.Any(w => crashed[0].Folder is { } f && w.Has(f)))
        {
            return new StartPlan
            {
                Opens = true,
                Folder = crashed[0].Folder,
                Backups = crashed[0].Backups is { } left ? [left] : [],
                Settled = [crashed[0]],
            };
        }

        var send = new List<(WindowInfo Window, IReadOnlyList<string> Paths)>();
        var toOpen = new List<string>();
        var empty = request.NewWindow || open[0].Folder is not null ? null : open[0];
        foreach (var folder in folders)
        {
            if (open.FirstOrDefault(w => w.Has(folder)) is { } there)
            {
                send.Add((there, []));
            }
            else if (empty is not null)
            {
                send.Add((empty, [folder]));
                empty = null;
            }
            else
            {
                toOpen.Add(folder);
            }
        }

        var files = new List<string>();
        foreach (var group in request.Files.GroupBy(f => WindowFor(f, open) ?? (toOpen.Count > 0 || request.NewWindow ? null : open[0])))
        {
            if (group.Key is { } window)
            {
                send.Add((window, group.ToList()));
            }
            else
            {
                files.AddRange(group);
            }
        }

        var opens = toOpen.Count > 0 || files.Count > 0 || (request.NewWindow && folders.Count == 0);
        if (!opens && send.Count == 0)
        {
            send.Add((open[0], [])); // the shortcut once more: the window comes to the front
        }

        var own = toOpen.FirstOrDefault();
        var settled = crashed.Where(w => own is not null && w.Has(own)).ToList();
        return new StartPlan
        {
            Opens = opens,
            Folder = own,
            Files = files,
            Send = send,
            Start = toOpen.Skip(1).Select(f => new WindowToStart(f)).ToList(),
            Backups = settled.Select(w => w.Backups).Append(request.Backups).OfType<string>().Distinct().ToList(),
            Settled = settled,
        };
    }

    /// <summary>The window whose project the file is in; the innermost, if projects are inside each other.</summary>
    public static WindowInfo? WindowFor(string file, IEnumerable<WindowInfo> open) => open
        .Where(w => w.Folder is { } folder && file.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        .MaxBy(w => w.Folder!.Length);

    private sealed class PathComparer : IEqualityComparer<string>
    {
        public static readonly PathComparer Instance = new();

        public bool Equals(string? a, string? b) => a is null || b is null ? a == b : WindowInfo.SamePath(a, b);

        public int GetHashCode(string path) => StringComparer.OrdinalIgnoreCase.GetHashCode(Path.TrimEndingDirectorySeparator(path));
    }
}
