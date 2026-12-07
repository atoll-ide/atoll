using System;

namespace Atoll.Sdk;

/// <summary>How a file tab with a pane (<see cref="IEditorPane"/>) is shown.</summary>
public enum EditorPaneMode
{
    /// <summary>Only the code.</summary>
    Code,

    /// <summary>The code on the left, the pane on the right.</summary>
    Split,

    /// <summary>Only the pane, instead of the code.</summary>
    Pane
}

/// <summary>
/// A plugin's control attached to a file tab (e.g. the Markdown preview), shown next to the code or
/// instead of it. The tab gets "Код / Рядом / Просмотр" buttons; the mode is remembered per file.
/// The control is created the first time it is shown. Dispose to remove the pane from the tab.
/// </summary>
public interface IEditorPane : IDisposable
{
    IEditorDocument Document { get; }

    EditorPaneMode Mode { get; set; }

    /// <summary>The control is on screen: the tab is active and the mode is not <see cref="EditorPaneMode.Code"/>.</summary>
    bool IsShown { get; }

    /// <summary>Mode or visibility changed (see <see cref="IsShown"/>).</summary>
    event Action? Changed;

    /// <summary>
    /// The editor scrolled while the pane is shown next to it: the zero-based line at the top of the
    /// editor, with the fraction of it scrolled away (12.5 = half of line 12 is above the top).
    /// </summary>
    event Action<double>? EditorScrolled;

    /// <summary>Same as the last <see cref="EditorScrolled"/> value; 0 when the tab is not active.</summary>
    double EditorTopLine { get; }

    /// <summary>Shows the code (switching from <see cref="EditorPaneMode.Pane"/> to the code) with the caret on a zero-based line.</summary>
    void RevealInEditor(int line);
}
