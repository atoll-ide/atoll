using System;
using System.Collections.Generic;

namespace Atoll.Core.Editing;

/// <summary>A closed file tab: enough to open it again where it was.</summary>
public sealed record ClosedTab(string Path, int CaretOffset);

/// <summary>
/// Recently closed file tabs for Ctrl+Shift+T: the last closed comes back first; a file closed twice
/// is remembered once (at its latest position); at most <see cref="Capacity"/> are kept.
/// </summary>
public sealed class ClosedTabs
{
    public const int Capacity = 20;

    private readonly List<ClosedTab> _stack = new();

    public int Count => _stack.Count;

    public void Push(string path, int caretOffset)
    {
        _stack.RemoveAll(t => string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase));
        _stack.Add(new ClosedTab(path, Math.Max(0, caretOffset)));
        if (_stack.Count > Capacity)
        {
            _stack.RemoveAt(0);
        }
    }

    /// <summary>The most recently closed tab whose file still passes <paramref name="exists"/>; files gone from disk are dropped.</summary>
    public ClosedTab? Pop(Func<string, bool> exists)
    {
        while (_stack.Count > 0)
        {
            var last = _stack[^1];
            _stack.RemoveAt(_stack.Count - 1);
            if (exists(last.Path))
            {
                return last;
            }
        }

        return null;
    }

    public void Clear() => _stack.Clear();

    /// <summary>The file was opened again by other means: it is no longer "closed".</summary>
    public void Forget(string path) =>
        _stack.RemoveAll(t => string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase));
}
