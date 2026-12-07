using System;
using Atoll.App.Editor;
using Atoll.Core.Files;

namespace Atoll.App;

/// <summary>Several carets: Alt+click, Ctrl+D, Ctrl+Shift+L, Ctrl+Alt+↑/↓ (see <see cref="MultiCursorController"/>).</summary>
public partial class MainWindow
{
    private void InitMultiCursor()
    {
        Func<bool> inEditor = () => _active is { HasEditor: true } && !PaletteLayer.IsVisible && !IsTerminalFocused();
        Command("editor.addNextOccurrence", "Добавить следующее вхождение в выделение", "Ctrl+D", () => _multiCursor.AddNextOccurrence(), inEditor);
        Command("editor.selectAllOccurrences", "Выделить все вхождения", "Ctrl+Shift+L", () => _multiCursor.SelectAllOccurrences(), inEditor);
        Command("editor.addCaretAbove", "Добавить курсор строкой выше", "Ctrl+Alt+Up", () => _multiCursor.AddCaretOnLine(above: true), inEditor);
        Command("editor.addCaretBelow", "Добавить курсор строкой ниже", "Ctrl+Alt+Down", () => _multiCursor.AddCaretOnLine(above: false), inEditor);
    }

    /// <summary>The line break of the active file (a new file or mixed endings: the system's).</summary>
    private string NewlineOfActive() => _active?.Format?.LineEnding switch
    {
        LineEnding.CrLf => "\r\n",
        LineEnding.Lf => "\n",
        LineEnding.Cr => "\r",
        _ => Environment.NewLine,
    };
}
