using System;
using Atoll.App.Editor;
using Atoll.Core.Editing;
using Atoll.Core.Files;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>Several carets: Alt+click, Ctrl+D, Ctrl+Shift+L, Ctrl+Alt+↑/↓ (see <see cref="MultiCursorController"/>).</summary>
public partial class MainWindow
{
    private void InitMultiCursor()
    {
        Func<bool> inEditor = () => _active is { HasEditor: true } && !PaletteLayer.IsVisible && !IsTerminalFocused();
        Command("editor.addNextOccurrence", L.T("command.editor.addNextOccurrence", "Add Next Occurrence to Selection"), "Ctrl+D", () => _multiCursor.AddNextOccurrence(), inEditor);
        Command("editor.selectAllOccurrences", L.T("command.editor.selectAllOccurrences", "Select All Occurrences"), "Ctrl+Shift+L", () => _multiCursor.SelectAllOccurrences(), inEditor);
        Command("editor.addCaretAbove", L.T("command.editor.addCaretAbove", "Add Cursor Above"), "Ctrl+Alt+Up", () => _multiCursor.AddCaretOnLine(above: true), inEditor);
        Command("editor.addCaretBelow", L.T("command.editor.addCaretBelow", "Add Cursor Below"), "Ctrl+Alt+Down", () => _multiCursor.AddCaretOnLine(above: false), inEditor);
    }

    /// <summary>The line break of the active file (a new file or mixed endings: the project's rule, else the system's).</summary>
    private string NewlineOfActive() => _active?.Format?.LineEnding switch
    {
        LineEnding.CrLf => "\r\n",
        LineEnding.Lf => "\n",
        LineEnding.Cr => "\r",
        _ => _active?.Rules.LineEnding is { } wanted ? SaveRules.Characters(wanted) : Environment.NewLine,
    };
}
