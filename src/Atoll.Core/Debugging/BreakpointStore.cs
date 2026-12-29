using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;

namespace Atoll.Core.Debugging;

/// <summary>What the debugger said about a breakpoint in the running session.</summary>
public enum BreakpointState
{
    /// <summary>No session, or not sent yet.</summary>
    Unknown,

    /// <summary>The debugger set it: it can stop there.</summary>
    Verified,

    /// <summary>The debugger could not set it (no code on that line, the file is not loaded yet).</summary>
    Unverified,
}

/// <summary>A breakpoint on a line of a file. Lines count from 1.</summary>
public sealed class Breakpoint
{
    public int Line { get; set; }

    /// <summary>A disabled breakpoint stays in the gutter but is not sent to the debugger.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Stop only when this expression is true.</summary>
    public string? Condition { get; set; }

    /// <summary>Stop only when hit this many times.</summary>
    public string? HitCondition { get; set; }

    /// <summary>A logpoint: print this instead of stopping.</summary>
    public string? LogMessage { get; set; }

    [JsonIgnore]
    public BreakpointState State { get; set; }

    /// <summary>Why the debugger could not set it, or null.</summary>
    [JsonIgnore]
    public string? Message { get; set; }

    /// <summary>
    /// What each connection of the session said (a program of several processes has one per process): its id there for
    /// "breakpoint" events, and whether it is set. Set in one process is set: the others may never load the file.
    /// </summary>
    private readonly Dictionary<object, DapBreakpoint> _answers = new();

    public bool HasCondition => !string.IsNullOrEmpty(Condition) || !string.IsNullOrEmpty(HitCondition);

    public bool IsLogpoint => !string.IsNullOrEmpty(LogMessage);

    /// <summary>The breakpoint with its state, without the debugger's ids.</summary>
    public Breakpoint Copy() => new()
    {
        Line = Line, Enabled = Enabled, Condition = Condition, HitCondition = HitCondition, LogMessage = LogMessage,
        State = State, Message = Message,
    };

    internal bool HasId(object source, int id) => _answers.TryGetValue(source, out var said) && said.Id == id;

    /// <summary>Records what a connection said, or (null) that it is gone.</summary>
    internal void Answer(object source, DapBreakpoint? said)
    {
        if (said is null)
        {
            _answers.Remove(source);
        }
        else
        {
            _answers[source] = said;
        }

        var shown = _answers.Values.FirstOrDefault(a => a.Verified) ?? said ?? _answers.Values.FirstOrDefault();
        State = shown is null ? BreakpointState.Unknown : shown.Verified ? BreakpointState.Verified : BreakpointState.Unverified;
        Message = BreakpointStore.Readable(shown?.Message);
    }

    internal bool HasAnswer(object source) => _answers.ContainsKey(source);

    internal void Forget()
    {
        _answers.Clear();
        State = BreakpointState.Unknown;
        Message = null;
    }
}

/// <summary>
/// All breakpoints, by file. Thread-safe: the editor changes it on the UI thread, the debugging session
/// reads it and records what the debugger said on its own thread. Lists come out sorted by line, copied.
/// </summary>
public sealed class BreakpointStore
{
    /// <summary>
    /// The debugger's word on a breakpoint, or null when it is no text for people: js-debug run outside VS Code sends
    /// keys of its own translations ("breakpoint.provisionalBreakpoint").
    /// </summary>
    internal static string? Readable(string? message) =>
        message is { Length: > 0 } text && text.Any(char.IsWhiteSpace) ? text : null;

    private readonly object _gate = new();
    private readonly Dictionary<string, List<Breakpoint>> _byFile = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The breakpoints of a file changed in a way the debugger must hear about (added, removed, enabled,
    /// condition, moved by an edit). The full path.
    /// </summary>
    public event Action<string>? Changed;

    /// <summary>Only what the debugger said changed (verified or not): redraw, nothing to send.</summary>
    public event Action<string>? StatesChanged;

    public IReadOnlyList<string> Files
    {
        get
        {
            lock (_gate)
            {
                return _byFile.Where(f => f.Value.Count > 0).Select(f => f.Key).ToList();
            }
        }
    }

    public IReadOnlyList<Breakpoint> For(string path)
    {
        lock (_gate)
        {
            return _byFile.TryGetValue(Key(path), out var list) ? list.Select(b => b.Copy()).ToList() : Array.Empty<Breakpoint>();
        }
    }

    public Breakpoint? At(string path, int line)
    {
        lock (_gate)
        {
            return _byFile.TryGetValue(Key(path), out var list) ? list.FirstOrDefault(b => b.Line == line)?.Copy() : null;
        }
    }

    /// <summary>Adds a breakpoint on the line, or removes the one there. True: one was added.</summary>
    public bool Toggle(string path, int line)
    {
        bool added;
        lock (_gate)
        {
            var list = ListFor(path);
            var existing = list.FindIndex(b => b.Line == line);
            added = existing < 0;
            if (added)
            {
                list.Add(new Breakpoint { Line = line });
                list.Sort((a, b) => a.Line.CompareTo(b.Line));
            }
            else
            {
                list.RemoveAt(existing);
            }
        }

        Changed?.Invoke(Key(path));
        return added;
    }

    /// <summary>Puts a breakpoint on its line, replacing the one there (conditions, logpoints, enabling).</summary>
    public void Set(string path, Breakpoint breakpoint)
    {
        lock (_gate)
        {
            var list = ListFor(path);
            list.RemoveAll(b => b.Line == breakpoint.Line);
            var copy = breakpoint.Copy();
            copy.Forget();
            list.Add(copy);
            list.Sort((a, b) => a.Line.CompareTo(b.Line));
        }

        Changed?.Invoke(Key(path));
    }

    public bool Remove(string path, int line)
    {
        bool removed;
        lock (_gate)
        {
            removed = _byFile.TryGetValue(Key(path), out var list) && list.RemoveAll(b => b.Line == line) > 0;
        }

        if (removed)
        {
            Changed?.Invoke(Key(path));
        }

        return removed;
    }

    /// <summary>A file, or a folder with files, was renamed: its breakpoints go with it.</summary>
    public void Move(string from, string to)
    {
        var changed = new List<string>();
        lock (_gate)
        {
            foreach (var old in _byFile.Keys.ToList())
            {
                if (Atoll.Core.Files.FileOperations.Follow(old, Key(from), Key(to)) is not { } path || !_byFile.Remove(old, out var list))
                {
                    continue;
                }

                foreach (var breakpoint in list)
                {
                    breakpoint.Forget();
                }

                _byFile[path] = list;
                changed.Add(old);
                changed.Add(path);
            }
        }

        foreach (var path in changed.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Changed?.Invoke(path);
        }
    }

    /// <summary>Removes every breakpoint; the files that had some.</summary>
    public IReadOnlyList<string> Clear()
    {
        List<string> files;
        lock (_gate)
        {
            files = _byFile.Where(f => f.Value.Count > 0).Select(f => f.Key).ToList();
            _byFile.Clear();
        }

        foreach (var file in files)
        {
            Changed?.Invoke(file);
        }

        return files;
    }

    /// <summary>
    /// Keeps breakpoints on their code when one change replaces several lines with several others — a file reloaded
    /// from disk (one change from the first difference to the last), "Replace All" on an open file (the whole text):
    /// <paramref name="oldLines"/> were lines <paramref name="firstLine"/>… before it, <paramref name="newLines"/> are
    /// after it. Lines the same at the start and the end of the block keep their breakpoints; in the part that
    /// differs a breakpoint follows its line's text when it is still there, and with as many lines as before it stays
    /// on its line, so a replacement that adds no lines moves nothing.
    /// </summary>
    public void ReplaceLines(string path, int firstLine, IReadOnlyList<string> oldLines, IReadOnlyList<string> newLines)
    {
        if (oldLines.Count == 0 || newLines.Count == 0)
        {
            return;
        }

        bool changed;
        lock (_gate)
        {
            if (!_byFile.TryGetValue(Key(path), out var list) || list.Count == 0)
            {
                return;
            }

            int o = oldLines.Count, n = newLines.Count, delta = n - o;
            var head = 0;
            while (head < o && head < n && oldLines[head] == newLines[head])
            {
                head++;
            }

            var tail = 0;
            while (tail < o - head && tail < n - head && oldLines[o - 1 - tail] == newLines[n - 1 - tail])
            {
                tail++;
            }

            var before = list.Select(b => b.Line).ToList();
            var next = head; // in the differing part, a line's text is looked for after the last one found
            int? lastOld = null, lastNew = null;
            foreach (var breakpoint in list) // sorted by line
            {
                var i = breakpoint.Line - firstLine;
                if (i < 0)
                {
                    continue; // above the change
                }

                if (i >= o)
                {
                    breakpoint.Line += delta; // below it
                    continue;
                }

                int j;
                if (i < head)
                {
                    j = i;
                }
                else if (i >= o - tail)
                {
                    j = i + delta;
                }
                else if (o == n)
                {
                    j = i; // as many lines as before: each stays on its line
                }
                else
                {
                    var found = -1;
                    for (var k = next; k < n - tail; k++)
                    {
                        if (newLines[k] == oldLines[i])
                        {
                            found = k;
                            break;
                        }
                    }

                    if (found >= 0)
                    {
                        j = found;
                        next = found + 1;
                    }
                    else
                    {
                        // Its text is gone: as far below the last line found as it was, inside the differing part.
                        j = lastOld is { } lo && lastNew is { } ln ? ln + (i - lo) : head + (i - head);
                        j = Math.Clamp(j, head, Math.Max(head, n - tail - 1));
                    }

                    lastOld = i;
                    lastNew = j;
                }

                breakpoint.Line = firstLine + Math.Clamp(j, 0, n - 1);
            }

            var seen = new HashSet<int>();
            list.RemoveAll(b => !seen.Add(b.Line));
            list.Sort((a, b) => a.Line.CompareTo(b.Line));
            changed = !before.SequenceEqual(list.Select(b => b.Line));
        }

        if (changed)
        {
            Changed?.Invoke(Key(path));
        }
    }

    /// <summary>
    /// Keeps breakpoints on their code when the text changes. An edit starting on <paramref name="line"/>
    /// removed <paramref name="removedBreaks"/> line breaks and added <paramref name="addedBreaks"/>.
    /// Lines below it move by the difference; lines the edit joined into <paramref name="line"/> end there
    /// (one breakpoint per line). <paramref name="atLineStart"/>: the edit starts before the line's first
    /// character, so new lines push the line itself down (Enter at the start of a line).
    /// </summary>
    public void ShiftLines(string path, int line, bool atLineStart, int removedBreaks, int addedBreaks)
    {
        if (removedBreaks == 0 && addedBreaks == 0)
        {
            return;
        }

        bool changed;
        lock (_gate)
        {
            if (!_byFile.TryGetValue(Key(path), out var list) || list.Count == 0)
            {
                return;
            }

            var delta = addedBreaks - removedBreaks;
            var before = list.Select(b => b.Line).ToList();
            Breakpoint? survivor = null;
            foreach (var breakpoint in list)
            {
                if (breakpoint.Line > line + removedBreaks)
                {
                    breakpoint.Line += delta; // below the edit
                }
                else if (breakpoint.Line > line)
                {
                    if (atLineStart && breakpoint.Line == line + removedBreaks)
                    {
                        survivor = breakpoint; // whole lines deleted from the start of the edit's line: this line's code moved up into it
                    }

                    breakpoint.Line = line + (atLineStart && removedBreaks == 0 ? addedBreaks : 0); // inside: joined into the edit's line
                }
                else if (breakpoint.Line == line && atLineStart && removedBreaks == 0)
                {
                    breakpoint.Line += addedBreaks; // new lines inserted above it
                }
            }

            // Two on one line after a join: the first stays — unless the edit's line itself was deleted, then the one
            // of the code that is there now.
            if (survivor is not null)
            {
                list.RemoveAll(b => !ReferenceEquals(b, survivor) && b.Line == survivor.Line);
            }

            var seen = new HashSet<int>();
            list.RemoveAll(b => !seen.Add(b.Line));
            list.Sort((a, b) => a.Line.CompareTo(b.Line));
            changed = !before.SequenceEqual(list.Select(b => b.Line));
        }

        if (changed)
        {
            Changed?.Invoke(Key(path));
        }
    }

    /// <summary>
    /// Records the debugger's answer to setBreakpoints: <paramref name="sent"/> is what was sent (the enabled
    /// breakpoints by line), <paramref name="answer"/> the debugger's list in the same order. A breakpoint the
    /// debugger moved (no code on its line) goes to the line it was set on.
    /// </summary>
    /// <param name="source">The connection that answered: ids are its own.</param>
    public void ApplyAnswer(string path, IReadOnlyList<int> sent, IReadOnlyList<DapBreakpoint> answer, object? source = null)
    {
        source ??= this;
        var moved = false;
        lock (_gate)
        {
            if (!_byFile.TryGetValue(Key(path), out var list))
            {
                return;
            }

            for (var i = 0; i < sent.Count; i++)
            {
                var breakpoint = list.FirstOrDefault(b => b.Line == sent[i] && b.Enabled);
                if (breakpoint is null)
                {
                    continue; // changed since it was sent: the next answer covers it
                }

                if (i >= answer.Count)
                {
                    breakpoint.Answer(source, null);
                    continue;
                }

                var said = answer[i];
                breakpoint.Answer(source, said);
                if (said.Verified && said.Line is { } actual && actual > 0 && actual != breakpoint.Line
                    && list.All(b => b.Line != actual))
                {
                    breakpoint.Line = actual;
                    moved = true;
                }
            }

            if (moved)
            {
                list.Sort((a, b) => a.Line.CompareTo(b.Line));
            }
        }

        StatesChanged?.Invoke(Key(path));
    }

    /// <summary>A "breakpoint" event: the debugger verified (or dropped) one later, e.g. when a module loaded.</summary>
    public string? ApplyEvent(DapBreakpoint said, object? source = null)
    {
        source ??= this;
        if (said.Id is not { } id)
        {
            return null;
        }

        string? path = null;
        lock (_gate)
        {
            foreach (var (file, list) in _byFile)
            {
                if (list.FirstOrDefault(b => b.HasId(source, id)) is { } breakpoint)
                {
                    breakpoint.Answer(source, said);
                    if (said.Verified && said.Line is { } actual && actual > 0 && list.All(b => b.Line != actual))
                    {
                        breakpoint.Line = actual;
                        list.Sort((a, b) => a.Line.CompareTo(b.Line));
                    }

                    path = file;
                    break;
                }
            }
        }

        if (path is not null)
        {
            StatesChanged?.Invoke(path); // outside the lock: handlers read the store
        }

        return path;
    }

    /// <summary>
    /// The program stopped on these breakpoints (the debugger's ids): they are bound, whatever was said before —
    /// js-debug, attached to a running program, answers "not bound yet" and never says otherwise.
    /// </summary>
    public void MarkHit(IReadOnlyCollection<int> ids, object? source = null)
    {
        source ??= this;
        var changed = new List<string>();
        lock (_gate)
        {
            foreach (var (file, list) in _byFile)
            {
                foreach (var id in ids)
                {
                    if (list.FirstOrDefault(b => b.HasId(source, id) && b.State != BreakpointState.Verified) is not { } breakpoint)
                    {
                        continue;
                    }

                    breakpoint.Answer(source, new DapBreakpoint { Id = id, Verified = true });
                    if (!changed.Contains(file))
                    {
                        changed.Add(file);
                    }
                }
            }
        }

        foreach (var file in changed)
        {
            StatesChanged?.Invoke(file);
        }
    }

    /// <summary>One process of the program ended: what its connection said no longer holds.</summary>
    public void ForgetSource(object source)
    {
        var changed = new List<string>();
        lock (_gate)
        {
            foreach (var (file, list) in _byFile)
            {
                foreach (var breakpoint in list.Where(b => b.HasAnswer(source)))
                {
                    breakpoint.Answer(source, null);
                    if (!changed.Contains(file))
                    {
                        changed.Add(file);
                    }
                }
            }
        }

        foreach (var file in changed)
        {
            StatesChanged?.Invoke(file);
        }
    }

    /// <summary>The session ended: what the debugger said no longer holds.</summary>
    public void ForgetStates()
    {
        List<string> files;
        lock (_gate)
        {
            foreach (var breakpoint in _byFile.Values.SelectMany(l => l))
            {
                breakpoint.Forget();
            }

            files = _byFile.Keys.ToList();
        }

        foreach (var file in files)
        {
            StatesChanged?.Invoke(file);
        }
    }

    /// <summary>For saving: every file with its breakpoints.</summary>
    public Dictionary<string, List<Breakpoint>> Snapshot()
    {
        lock (_gate)
        {
            return _byFile.Where(f => f.Value.Count > 0)
                .ToDictionary(f => f.Key, f => f.Value.Select(b => b.Copy()).ToList(), StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Replaces everything with saved breakpoints (bad lines and repeats are dropped).</summary>
    public void Load(IReadOnlyDictionary<string, List<Breakpoint>>? saved)
    {
        var changed = Clear();
        lock (_gate)
        {
            foreach (var (file, list) in saved ?? new Dictionary<string, List<Breakpoint>>())
            {
                var seen = new HashSet<int>();
                var clean = list.Where(b => b.Line > 0 && seen.Add(b.Line)).Select(b => b.Copy()).OrderBy(b => b.Line).ToList();
                if (clean.Count > 0 && file.Length > 0)
                {
                    _byFile[Key(file)] = clean;
                }
            }

            changed = changed.Union(_byFile.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        }

        foreach (var file in changed)
        {
            StatesChanged?.Invoke(file);
        }
    }

    /// <summary>
    /// The breakpoints as another window of the IDE saved them. Files where nothing is different keep theirs, with what
    /// the debugger said; no <see cref="Changed"/>: there is nothing new to save.
    /// </summary>
    public void TakeOver(IReadOnlyDictionary<string, List<Breakpoint>> saved)
    {
        static bool Same(List<Breakpoint> a, List<Breakpoint> b) => a.Count == b.Count && a.Zip(b).All(p =>
            (p.First.Line, p.First.Enabled, p.First.Condition, p.First.HitCondition, p.First.LogMessage)
            == (p.Second.Line, p.Second.Enabled, p.Second.Condition, p.Second.HitCondition, p.Second.LogMessage));

        var changed = new List<string>();
        lock (_gate)
        {
            var theirs = saved.Where(f => f.Key.Length > 0).ToDictionary(f => Key(f.Key),
                f => f.Value.Where(b => b.Line > 0).DistinctBy(b => b.Line).OrderBy(b => b.Line).Select(b => b.Copy()).ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (var file in _byFile.Keys.Union(theirs.Keys, StringComparer.OrdinalIgnoreCase).ToList())
            {
                var now = theirs.GetValueOrDefault(file) ?? [];
                if (Same(_byFile.GetValueOrDefault(file) ?? [], now))
                {
                    continue;
                }

                changed.Add(file);
                if (now.Count > 0)
                {
                    _byFile[file] = now;
                }
                else
                {
                    _byFile.Remove(file);
                }
            }
        }

        foreach (var file in changed)
        {
            StatesChanged?.Invoke(file);
        }
    }

    private List<Breakpoint> ListFor(string path)
    {
        var key = Key(path);
        if (!_byFile.TryGetValue(key, out var list))
        {
            list = new List<Breakpoint>();
            _byFile[key] = list;
        }

        return list;
    }

    private static string Key(string path) => Path.GetFullPath(path);
}
