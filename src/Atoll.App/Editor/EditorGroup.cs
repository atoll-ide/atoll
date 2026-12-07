using System.Collections.ObjectModel;
using Avalonia.Controls;
using Atoll.App.UI;

namespace Atoll.App.Editor;

/// <summary>
/// One half of the editor area: its tabs (in strip order), the active one, its code editor and the state of
/// the pane shown next to the code. Every tab belongs to exactly one group (<see cref="EditorTab.Group"/>).
/// </summary>
public sealed class EditorGroup
{
    public EditorGroup(EditorGroupView ui, EditorView view)
    {
        Ui = ui;
        View = view;
    }

    public EditorGroupView Ui { get; }
    public EditorView View { get; }

    public ObservableCollection<EditorTab> Tabs { get; } = new();

    /// <summary>The tab shown in this half, or null when it has none.</summary>
    public EditorTab? Active { get; set; }

    /// <summary>The pane (Markdown preview) shown in this half, or null.</summary>
    public EditorPaneHandle? ShownPane { get; set; }

    // Widths of the code and the pane in the side-by-side mode (kept when the splitter is dragged).
    public GridLength SplitCodeWidth { get; set; } = new(1, GridUnitType.Star);
    public GridLength SplitPaneWidth { get; set; } = new(1, GridUnitType.Star);
    public bool LayoutIsSplit { get; set; }

    /// <summary>The tab whose scroll position is still being put back after it was shown.</summary>
    public EditorTab? RestoringScroll { get; set; }
}
