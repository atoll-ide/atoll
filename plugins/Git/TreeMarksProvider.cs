using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GitPlugin.Core;
using Atoll.Sdk;

namespace GitPlugin;

/// <summary>
/// Git status in the file tree. Refreshed shortly after a save, a return to the window, a git
/// operation; one refresh at a time (two git calls of ~25 ms each on this repository).
/// </summary>
internal sealed class TreeMarksProvider : IFileDecorationProvider
{
    private static readonly TimeSpan Gather = TimeSpan.FromMilliseconds(300);

    private readonly GitPluginEntry _owner;
    private IReadOnlyDictionary<string, FileDecoration> _marks = new Dictionary<string, FileDecoration>();
    private List<string> _ignored = new();
    private bool _running;
    private bool _again;
    private int _generation;

    public TreeMarksProvider(GitPluginEntry owner) => _owner = owner;

    public IReadOnlyDictionary<string, FileDecoration> Decorations => _marks;

    public event Action? Changed;

    /// <summary>Asks for a refresh; several requests close together make one.</summary>
    public void RefreshSoon()
    {
        var generation = ++_generation;
        _ = Task.Delay(Gather).ContinueWith(_ => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (generation == _generation)
            {
                _ = RefreshAsync();
            }
        }), TaskScheduler.Default);
    }

    /// <summary>The Git tab already read the status: show it without asking git again.</summary>
    public void ShowStatus(GitStatus status)
    {
        if (_owner.Git is { } git)
        {
            Set(GitTreeMarks.Build(status, _ignored, git.FullPath));
        }
    }

    public void Clear()
    {
        _ignored = new();
        Set(new Dictionary<string, FileDecoration>());
    }

    private async Task RefreshAsync()
    {
        if (_running)
        {
            _again = true;
            return;
        }

        _running = true;
        try
        {
            do
            {
                _again = false;
                var git = _owner.Git;
                if (git is null)
                {
                    Clear();
                    return;
                }

                GitStatus status;
                List<string> ignored;
                try
                {
                    status = await git.GetStatusAsync();
                    ignored = await git.GetIgnoredAsync();
                }
                catch (Exception)
                {
                    return; // no git, a broken repository: the tree simply shows no marks
                }

                if (_owner.Git != git)
                {
                    continue; // another folder was opened meanwhile
                }

                _ignored = ignored;
                Set(GitTreeMarks.Build(status, ignored, git.FullPath));
            }
            while (_again);
        }
        finally
        {
            _running = false;
        }
    }

    private void Set(IReadOnlyDictionary<string, FileDecoration> marks)
    {
        _marks = marks;
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, mark) in marks)
        {
            if (mark.Kind == FileDecorationKind.Conflict)
            {
                conflicts.Add(path);
            }
        }

        Conflicts = conflicts;
        Changed?.Invoke();
    }

    /// <summary>Full paths of files git reports as conflicted (from the last status).</summary>
    public IReadOnlySet<string> Conflicts { get; private set; } = new HashSet<string>();
}
