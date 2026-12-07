using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GitPlugin.Core;
using Atoll.Core.Editing;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace GitPlugin;

/// <summary>
/// Git next to the code: marks of lines changed since the last commit (recounted shortly after each
/// edit, against the committed text kept in memory) and, on demand, the blame column.
/// </summary>
internal sealed class EditorGutter
{
    private const string Source = "git";
    private const int MaxLength = 2_000_000;
    private static readonly TimeSpan EditDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan BlameDelay = TimeSpan.FromSeconds(1);

    private readonly GitPluginEntry _owner;
    private readonly Dictionary<string, string?> _committed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<IEditorDocument, int> _pending = new();
    private readonly HashSet<IEditorDocument> _watched = new();
    private string? _head;
    private IEditorService? _editor;

    private readonly EditorConflicts _conflicts;

    public EditorGutter(GitPluginEntry owner)
    {
        _owner = owner;
        _conflicts = new EditorConflicts(owner);
    }

    /// <summary>
    /// The status changed (which files are conflicted; maybe a commit or a switch made in the Git tab):
    /// look at the open files again and check whether HEAD moved.
    /// </summary>
    public void OnStatusChanged()
    {
        if (_editor is not { } editor)
        {
            return;
        }

        foreach (var document in _watched)
        {
            _conflicts.Update(editor, document, _owner.ConflictPaths);
        }

        _ = RefreshAsync();
    }

    public void Attach(IEditorService editor)
    {
        _editor = editor;
        editor.DocumentOpened += OnOpened;
        editor.DocumentClosed += OnClosed;
        foreach (var document in editor.OpenDocuments)
        {
            OnOpened(document);
        }
    }

    public void Detach()
    {
        if (_editor is not { } editor)
        {
            return;
        }

        editor.DocumentOpened -= OnOpened;
        editor.DocumentClosed -= OnClosed;
        foreach (var document in _watched)
        {
            document.Changed -= OnChanged;
            editor.SetLineChanges(document, Source, []);
            editor.SetLineAnnotations(document, null);
            _conflicts.Clear(editor, document);
        }

        _watched.Clear();
        _committed.Clear();
        _editor = null;
    }

    private void OnOpened(IEditorDocument document)
    {
        if (_watched.Add(document))
        {
            document.Changed += OnChanged;
        }

        Schedule(document, TimeSpan.Zero);
    }

    private void OnClosed(IEditorDocument document)
    {
        document.Changed -= OnChanged;
        _watched.Remove(document);
        _pending.Remove(document);
        _committed.Remove(document.FilePath);
    }

    private void OnChanged(IEditorDocument document, DocumentChange change)
    {
        Schedule(document, EditDelay);
        if (_editor?.GetLineAnnotations(document) is not null)
        {
            ScheduleBlame(document);
        }
    }

    /// <summary>
    /// The repository changed (another folder, a commit, a branch switch, a pull): a new HEAD means new
    /// committed texts. Cheap when HEAD is the same.
    /// </summary>
    public async Task RefreshAsync()
    {
        string? head = null;
        if (_owner.Git is { } git)
        {
            var result = await git.RunAsync(["rev-parse", "HEAD"]);
            head = result.Success ? result.Output.Trim() + "|" + git.RepositoryRoot : "none|" + git.RepositoryRoot;
        }

        if (head == _head)
        {
            return;
        }

        _head = head;
        _committed.Clear();
        foreach (var document in _watched)
        {
            Schedule(document, TimeSpan.Zero);
        }
    }

    // ---------- line marks ----------

    private void Schedule(IEditorDocument document, TimeSpan delay)
    {
        var ticket = _pending.TryGetValue(document, out var old) ? old + 1 : 1;
        _pending[document] = ticket;
        _ = RunLaterAsync(document, ticket, delay);
    }

    private async Task RunLaterAsync(IEditorDocument document, int ticket, TimeSpan delay)
    {
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay);
        }

        if (!_pending.TryGetValue(document, out var current) || current != ticket)
        {
            return; // a newer edit asked again
        }

        if (_editor is { } editor && _watched.Contains(document))
        {
            _conflicts.Update(editor, document, _owner.ConflictPaths);
        }

        await UpdateChangesAsync(document);
    }

    private async Task UpdateChangesAsync(IEditorDocument document)
    {
        if (_editor is not { } editor || !_watched.Contains(document))
        {
            return;
        }

        var git = _owner.Git;
        if (git is null || document.Length > MaxLength || git.RelativePath(document.FilePath) is null)
        {
            editor.SetLineChanges(document, Source, []);
            return;
        }

        if (!_committed.TryGetValue(document.FilePath, out var committed))
        {
            try
            {
                committed = await git.GetCommittedTextAsync(document.FilePath);
            }
            catch (Exception)
            {
                committed = null;
            }

            if (_owner.Git != git || !_watched.Contains(document))
            {
                return;
            }

            _committed[document.FilePath] = committed;
        }

        if (committed is null)
        {
            editor.SetLineChanges(document, Source, []); // new file or outside git: nothing to compare with
            return;
        }

        var version = document.Version;
        var text = document.GetText();
        var changes = await Task.Run(() => LineChanges.Compare(committed, text)) ?? [];
        if (document.Version == version && _watched.Contains(document))
        {
            editor.SetLineChanges(document, Source, changes);
        }
    }

    // ---------- blame ----------

    /// <summary>Shows the blame column of the active file, or hides it if it is shown.</summary>
    public async Task ToggleBlameAsync()
    {
        if (_editor is not { Active: { } document } editor)
        {
            _owner.Host.SetStatus(L.T("git.blame.openFile", "Open a file to see the line authors"));
            return;
        }

        if (editor.GetLineAnnotations(document) is not null)
        {
            editor.SetLineAnnotations(document, null);
            _owner.Host.SetStatus(L.T("git.blame.hidden", "Git: line authors hidden"));
            return;
        }

        if (_owner.Git is not { } git || git.RelativePath(document.FilePath) is null)
        {
            _owner.Host.SetStatus(L.T("git.blame.notInRepo", "The file is not in a git repository"));
            return;
        }

        _owner.Host.SetStatus(L.T("git.blame.reading", "Git: reading the line authors…"));
        if (await BlameAsync(document) is { } count)
        {
            _owner.Host.SetStatus(L.T("git.blame.shown", "Git: line authors — commits in the file: {0}. Repeat the command to hide them.", count));
        }
    }

    private CancellationTokenSource? _blameDelay;

    private void ScheduleBlame(IEditorDocument document)
    {
        _blameDelay?.Cancel();
        _blameDelay = new CancellationTokenSource();
        var token = _blameDelay.Token;
        _ = Task.Delay(BlameDelay, token).ContinueWith(_ => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!token.IsCancellationRequested && _editor?.GetLineAnnotations(document) is not null)
            {
                _ = BlameAsync(document);
            }
        }), TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    /// <summary>Blames the text as it is in the editor; returns the number of commits, or null on failure.</summary>
    private async Task<int?> BlameAsync(IEditorDocument document)
    {
        if (_owner.Git is not { } git || _editor is not { } editor)
        {
            return null;
        }

        List<BlameLine> blame;
        try
        {
            blame = await git.GetBlameAsync(document.FilePath, document.GetText());
        }
        catch (Exception ex)
        {
            _owner.Host.SetStatus($"Git blame: {ex.Message}");
            return null;
        }

        if (!_watched.Contains(document))
        {
            return null;
        }

        var annotations = BlameParser.ToAnnotations(blame);
        editor.SetLineAnnotations(document, new LineAnnotations(annotations, a => _ = ShowCommitAsync(a, document.FilePath)));
        var commits = new HashSet<string>();
        foreach (var line in blame)
        {
            commits.Add(line.Commit.Hash);
        }

        return commits.Count;
    }

    private async Task ShowCommitAsync(LineAnnotation annotation, string path)
    {
        if (annotation.Key is not { } hash || hash.Trim('0').Length == 0 || _owner.Git is not { } git)
        {
            return;
        }

        _owner.Host.SetStatus(L.T("git.commit.opening", "Git: opening the commit {0}…", hash[..7]));
        try
        {
            var result = await git.RunAsync(["show", "--stat", "--patch", L.T("git.commit.format", "--format=commit %H%nAuthor: %an <%ae>%nDate:   %ad%n%n%B"), "--date=format:%d.%m.%Y %H:%M", hash]);
            if (!result.Success)
            {
                _owner.Host.SetStatus($"Git: {result.Message}");
                return;
            }

            _owner.Host.OpenDiff($"git.commit.{hash}", L.T("git.commit.title", "Commit {0}", hash[..7]), path, result.Output);
            _owner.Host.SetStatus(L.T("git.commit.status", "Git: commit {0}", hash[..7]));
        }
        catch (Exception ex)
        {
            _owner.Host.SetStatus(L.T("git.commit.failed", "Git: could not show the commit — {0}", ex.Message));
        }
    }
}
