using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Atoll.App.Editor;
using Atoll.Core.Editing;
using Atoll.Core.Files;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// The project's .editorconfig on open files. Indentation applies at once and wins over what the text shows;
/// trailing spaces and the last line break are put right by a normal save, not by an auto-save (spaces would
/// vanish while typing). Files that exist keep their encoding and line endings: another encoding can damage
/// them, other line endings make every line a change in Git — so those are only offered, in the status bar.
/// </summary>
public partial class MainWindow
{
    private const int FewEdits = 50;

    private int _editorConfigRound;

    /// <summary>Reads the disk: not for the UI thread.</summary>
    private static EditorConfigRules RulesFor(string path, bool enabled) => enabled ? EditorConfig.For(path) : EditorConfigRules.None;

    /// <summary>Reads the rules of every open file again: an .editorconfig, the disk or the setting has changed.</summary>
    private async Task RefreshEditorConfigAsync()
    {
        var round = ++_editorConfigRound;
        var paths = _tabs.Where(t => t is { Kind: TabKind.File, FilePath: not null }).Select(t => t.FilePath!).Distinct().ToList();
        if (paths.Count == 0)
        {
            return;
        }

        var enabled = EditorPrefs.EditorConfig;
        var rules = await Task.Run(() => paths.ToDictionary(p => p, p => RulesFor(p, enabled)));
        if (round != _editorConfigRound)
        {
            return; // a later look at the disk is on its way
        }

        foreach (var tab in _tabs.Where(t => t.Kind == TabKind.File && t.FilePath is not null))
        {
            if (rules.TryGetValue(tab.FilePath!, out var found))
            {
                UseRules(tab, found);
            }
        }
    }

    private void UseRules(EditorTab tab, EditorConfigRules rules)
    {
        if (tab.Rules == rules)
        {
            return;
        }

        tab.Rules = rules;
        tab.Indent = rules.Apply(tab.DetectedIndent, DefaultIndent);
        foreach (var group in _groups)
        {
            if (ReferenceEquals(group.Active, tab))
            {
                ApplyIndent(group.View.Editor, tab);
            }
        }

        if (ReferenceEquals(_active, tab))
        {
            ShowFormat();
        }
    }

    private static void ApplyIndent(AvaloniaEdit.TextEditor editor, EditorTab tab)
    {
        editor.Options.ConvertTabsToSpaces = !tab.Indent.UseTabs;
        editor.Options.IndentationSize = tab.Indent.Size;
    }

    /// <summary>Puts the text of a file about to be saved in order by its rules, in one undo step.</summary>
    /// <param name="whole">false for an auto-save: nothing the user could notice under the cursor.</param>
    private async Task ApplyRulesBeforeSaveAsync(EditorTab tab, bool whole)
    {
        var path = tab.FilePath!;
        var enabled = EditorPrefs.EditorConfig;
        var rules = await Task.Run(() => RulesFor(path, enabled));
        foreach (var same in SameFile(tab))
        {
            UseRules(same, rules);
        }

        // A file that had no line break yet has none to keep.
        var ending = tab.Format!.LineEnding == LineEnding.None ? rules.LineEnding : null;
        var trim = whole && rules.TrimTrailingWhitespace;
        var final = whole && rules.InsertFinalNewline;
        if (tab.IsLarge || (ending is null && !trim && !final))
        {
            return;
        }

        var document = tab.Document!;
        ApplySaveEdits(document, SaveRules.Edits(document.Text, trim, final ? NewlineAtEnd(document) : null, ending));
    }

    private static void ApplySaveEdits(AvaloniaEdit.Document.TextDocument document, List<SaveRules.Edit> edits)
    {
        if (edits.Count == 0)
        {
            return;
        }

        if (edits.Count <= FewEdits)
        {
            using (document.RunUpdate())
            {
                foreach (var edit in edits)
                {
                    document.Replace(edit.Offset, edit.Length, edit.Text);
                }
            }

            return;
        }

        // Every replacement is an event for the highlighting, the language server and the plugins: a hundred
        // thousand lines took over a minute. One replacement, with a map that keeps the caret and foldings.
        var map = new AvaloniaEdit.Document.OffsetChangeMap();
        var start = edits[^1].Offset;
        var end = edits[0].Offset + edits[0].Length;
        var text = new System.Text.StringBuilder(end - start + edits.Count);
        var at = start;
        for (var i = edits.Count - 1; i >= 0; i--)
        {
            text.Append(document.GetText(at, edits[i].Offset - at)).Append(edits[i].Text);
            at = edits[i].Offset + edits[i].Length;
        }

        foreach (var edit in edits)
        {
            map.Add(new AvaloniaEdit.Document.OffsetChangeMapEntry(edit.Offset, edit.Length, edit.Text.Length));
        }

        document.Replace(start, end - start, text.ToString(), map);
    }

    /// <summary>The line break the end of the file uses, or the system's in a file of one line.</summary>
    private static string NewlineAtEnd(AvaloniaEdit.Document.TextDocument document) =>
        AvaloniaEdit.Document.TextUtilities.GetNewLineFromDocument(document, document.LineCount);

    private IEnumerable<EditorTab> SameFile(EditorTab tab) => _tabs.Where(t => ReferenceEquals(t.Document, tab.Document)).ToList();

    // ---------- Status bar ----------

    /// <summary>Encoding, line endings and indentation of the active file.</summary>
    private void ShowFormat()
    {
        var file = _active is { Kind: TabKind.File, Format: not null } ? _active : null;
        EncodingText.Text = file?.Format!.EncodingLabel ?? "";
        IndentText.Text = file?.Indent.Label ?? "";
        ToolTip.SetTip(IndentText, file?.Rules.HasIndent == true
            ? L.T("status.indent.tip.rules", "Indentation by the project's .editorconfig")
            : L.T("status.indent.tip", "Indentation of the file (detected from its content)"));

        var current = file?.Format!.LineEnding ?? LineEnding.None;
        var wanted = file?.Rules.LineEnding;
        var differs = wanted is not null && current != LineEnding.None && current != wanted && !file!.IsLarge;
        LineEndingText.Text = file?.Format!.LineEndingLabel ?? "";
        LineEndingText.IsVisible = !differs;
        LineEndingButton.IsVisible = differs;
        if (differs)
        {
            var target = (file!.Format! with { LineEnding = wanted!.Value }).LineEndingLabel;
            LineEndingButtonText.Text = $"{file.Format!.LineEndingLabel} → {target}";
            var tip = L.T("status.lineEnding.convert", "The project's .editorconfig asks for {0} line endings. Click to convert this file", target);
            ToolTip.SetTip(LineEndingButton, tip);
            Avalonia.Automation.AutomationProperties.SetName(LineEndingButton, tip);
        }
    }

    private void OnLineEndingClick(object? sender, RoutedEventArgs e)
    {
        if (_active is not { Kind: TabKind.File, Document: { } document, Format: { } format, Rules.LineEnding: { } wanted } tab)
        {
            return;
        }

        ApplySaveEdits(document, SaveRules.Edits(document.Text, trimTrailingWhitespace: false, finalNewline: null, wanted));
        foreach (var same in SameFile(tab))
        {
            same.LineEndingOnDisk ??= format.LineEnding;
            same.Format = format with { LineEnding = wanted };
        }

        ShowFormat();
        StatusText.Text = L.T("status.lineEnding.converted", "{0}: line endings are {1} now. Save the file to keep them, Ctrl+Z takes it back",
            tab.Title, tab.Format!.LineEndingLabel);
        Editor.Focus();
    }

    /// <summary>The converted line endings are written, or taken back with Ctrl+Z.</summary>
    private void ForgetConversion(EditorTab tab, bool written)
    {
        if (tab.LineEndingOnDisk is { } before)
        {
            tab.LineEndingOnDisk = null;
            if (!written && tab.Format is { } format)
            {
                tab.Format = format with { LineEnding = before };
            }

            if (ReferenceEquals(tab, _active))
            {
                ShowFormat();
            }
        }
    }
}
