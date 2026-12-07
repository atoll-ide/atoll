using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GitPlugin.Core;
using Atoll.Core.Editing;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace GitPlugin;

/// <summary>
/// Merge conflicts in open files: the blocks are colored (ours, base, theirs, marker lines) and the
/// first marker line gets buttons "Взять моё / Взять их / Оба / Сравнить". Only for files git reports
/// as conflicted, so a document that merely shows such markers is left alone.
/// </summary>
internal sealed class EditorConflicts
{
    private const string Source = "git.conflict";

    private readonly GitPluginEntry _owner;
    private readonly HashSet<IEditorDocument> _hadConflicts = new();

    public EditorConflicts(GitPluginEntry owner) => _owner = owner;

    /// <summary>Re-reads the blocks of a document (after an edit, or when the status changed).</summary>
    public void Update(IEditorService editor, IEditorDocument document, IReadOnlySet<string> conflicted)
    {
        var lines = conflicted.Contains(document.FilePath) ? LineDiff.SplitLines(document.GetText()) : [];
        var conflicts = lines.Length == 0 ? [] : MergeConflicts.Find(lines);
        if (conflicts.Count == 0)
        {
            editor.SetLineHighlights(document, Source, []);
            editor.SetLineActions(document, Source, []);
            if (_hadConflicts.Remove(document) && conflicted.Contains(document.FilePath))
            {
                _owner.Host.SetStatus(L.T("git.conflicts.none", "No conflicts left in {0} — save it and mark the file resolved (✓ in the Git tab)", Path.GetFileName(document.FilePath)));
            }

            return;
        }

        _hadConflicts.Add(document);
        var highlights = new List<LineHighlight>();
        var actions = new List<LineActions>();
        foreach (var conflict in conflicts)
        {
            highlights.Add(new LineHighlight(conflict.StartLine, 1, LineHighlightKind.Marker));
            highlights.Add(new LineHighlight(conflict.OursFirst, conflict.OursCount, LineHighlightKind.Ours));
            if (conflict.BaseLine is { } baseLine)
            {
                highlights.Add(new LineHighlight(baseLine, 1, LineHighlightKind.Marker));
                highlights.Add(new LineHighlight(baseLine + 1, conflict.BaseCount, LineHighlightKind.Base));
            }

            highlights.Add(new LineHighlight(conflict.SeparatorLine, 1, LineHighlightKind.Marker));
            highlights.Add(new LineHighlight(conflict.TheirsFirst, conflict.TheirsCount, LineHighlightKind.Theirs));
            highlights.Add(new LineHighlight(conflict.EndLine, 1, LineHighlightKind.Marker));

            var start = conflict.StartLine;
            var ours = conflict.OursLabel.Length > 0 ? conflict.OursLabel : L.T("git.conflicts.yourBranch", "your branch");
            var theirs = conflict.TheirsLabel.Length > 0 ? conflict.TheirsLabel : L.T("git.conflicts.theirBranch", "the branch being merged");
            actions.Add(new LineActions(start,
            [
                new LineActionButton(L.T("git.conflicts.takeMine", "Take Mine"), L.T("git.conflicts.takeMine.tip", "Keep the “{0}” version (above “=======”)", ours), () => Resolve(editor, document, start, ConflictChoice.Ours)),
                new LineActionButton(L.T("git.conflicts.takeTheirs", "Take Theirs"), L.T("git.conflicts.takeTheirs.tip", "Keep the “{0}” version (below “=======”)", theirs), () => Resolve(editor, document, start, ConflictChoice.Theirs)),
                new LineActionButton(L.T("git.conflicts.both", "Both"), L.T("git.conflicts.both.tip", "Keep both versions: yours first, then theirs"), () => Resolve(editor, document, start, ConflictChoice.Both)),
                new LineActionButton(L.T("git.conflicts.compare", "Compare"), L.T("git.conflicts.compare.tip", "Show how the versions differ"), () => Compare(document, start)),
            ]));
        }

        editor.SetLineHighlights(document, Source, highlights);
        editor.SetLineActions(document, Source, actions);
    }

    public void Clear(IEditorService editor, IEditorDocument document)
    {
        _hadConflicts.Remove(document);
        editor.SetLineHighlights(document, Source, []);
        editor.SetLineActions(document, Source, []);
    }

    /// <summary>Replaces the block that starts at <paramref name="startLine"/> (read again from the current text) with one side.</summary>
    private void Resolve(IEditorService editor, IEditorDocument document, int startLine, ConflictChoice choice)
    {
        var text = document.GetText();
        var lines = LineDiff.SplitLines(text);
        if (MergeConflicts.Find(lines).FirstOrDefault(c => c.StartLine == startLine) is not { } conflict)
        {
            return; // the text changed under the button; the buttons are rebuilt right after
        }

        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var kept = MergeConflicts.Resolve(lines, conflict, choice);
        FileTextEdit edit;
        if (conflict.EndLine + 1 < lines.Length || text.EndsWith('\n'))
        {
            // Up to the start of the line after the block: kept lines keep their line ends.
            edit = new FileTextEdit(document.FilePath, conflict.StartLine, 0, conflict.EndLine + 1, 0,
                kept.Count == 0 ? "" : string.Join(newline, kept) + newline);
        }
        else
        {
            edit = new FileTextEdit(document.FilePath, conflict.StartLine, 0, conflict.EndLine, lines[conflict.EndLine].Length,
                string.Join(newline, kept));
        }

        _ = editor.ApplyEditAsync(new WorkspaceEdit([edit]));
    }

    private void Compare(IEditorDocument document, int startLine)
    {
        var lines = LineDiff.SplitLines(document.GetText());
        if (MergeConflicts.Find(lines).FirstOrDefault(c => c.StartLine == startLine) is not { } conflict)
        {
            return;
        }

        var ours = MergeConflicts.Resolve(lines, conflict, ConflictChoice.Ours);
        var theirs = MergeConflicts.Resolve(lines, conflict, ConflictChoice.Theirs);
        var diff = LineDiff.Compare(ours, theirs);
        var text = diff is null
            ? L.T("git.conflicts.tooDifferent", "The versions are too different to compare by lines.")
            : LineDiff.Unified(diff, L.T("git.conflicts.mine", "mine: {0}", conflict.OursLabel), L.T("git.conflicts.theirs", "theirs: {0}", conflict.TheirsLabel));
        _owner.Host.OpenDiff($"git.conflict.{document.FilePath}.{startLine}", L.T("git.conflicts.diffTitle", "Conflict: {0} — mine ↔ theirs", Path.GetFileName(document.FilePath)),
            document.FilePath, text.Length > 0 ? text : L.T("git.conflicts.same", "The versions are the same."));
    }
}
