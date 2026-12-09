using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Atoll.App.Editor;
using Atoll.App.UI;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Panes on file tabs (<see cref="IEditorPane"/>, e.g. the Markdown preview): the code, the code
/// with the pane next to it, or only the pane. The mode is remembered per file in the settings.
/// </summary>
public partial class MainWindow
{
    private const double PaneSplitterWidth = 6;

    public event Action? ThemeChanged;

    private void InitPanes()
    {
    }

    private void RaiseThemeChanged()
    {
        try
        {
            ThemeChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("status.pluginError", "Plugin error: {0}", ex.Message);
        }
    }

    IEditorPane IIdeHost.AttachEditorPane(IEditorDocument document, string title, Func<Control> createContent)
    {
        var tab = _tabs.FirstOrDefault(t => ReferenceEquals(t.EditorDocument, document))
                  ?? throw new ArgumentException("The document is not open in a tab", nameof(document));

        tab.Pane?.Dispose();
        var mode = tab.FilePath is { } path && Enum.TryParse<EditorPaneMode>(_settings.GetPaneMode(path), out var saved)
            ? saved
            : EditorPaneMode.Code;

        var pane = new EditorPaneHandle(document, title, createContent, mode, OnPaneModeSet, OnPaneDisposed,
            RevealPaneLine, _editorService.ReportError);
        tab.Pane = pane;
        if (tab.Group is { } group && ReferenceEquals(group.Active, tab))
        {
            InGroup(group, UpdateView);
        }

        return pane;
    }

    System.Threading.Tasks.Task IIdeHost.OpenFileAsync(string path) => OpenFileAsync(path, activate: true);

    System.Threading.Tasks.Task IIdeHost.OpenFileAtAsync(string path, int line, int character) =>
        NavigateToAsync(new SourceLocation(path, line, character, line, character));

    bool IIdeHost.IsDarkTheme => _palette?.IsDark ?? true;

    private EditorTab? TabOf(EditorPaneHandle pane) => _tabs.FirstOrDefault(t => ReferenceEquals(t.Pane, pane));

    private void OnPaneModeSet(EditorPaneHandle pane)
    {
        if (TabOf(pane) is not { } tab)
        {
            return;
        }

        if (tab.FilePath is { } path)
        {
            _settings.SetPaneMode(path, pane.Mode == EditorPaneMode.Code ? null : pane.Mode.ToString());
            SaveSession();
        }

        if (tab.Group is { } group && ReferenceEquals(group.Active, tab))
        {
            InGroup(group, ApplyPaneLayout);
            if (pane.Mode != EditorPaneMode.Pane)
            {
                group.View.Editor.Focus();
            }
        }
    }

    private void OnPaneDisposed(EditorPaneHandle pane)
    {
        var tab = TabOf(pane);
        if (tab is not null)
        {
            tab.Pane = null;
        }

        foreach (var group in _groups.Where(g => ReferenceEquals(g.ShownPane, pane)))
        {
            group.ShownPane = null;
        }

        if (tab?.Group is { } owner && ReferenceEquals(owner.Active, tab))
        {
            InGroup(owner, ApplyPaneLayout);
        }
    }

    /// <summary>Shows the code with the caret on a zero-based line (a double click in the preview).</summary>
    private void RevealPaneLine(EditorPaneHandle pane, int line)
    {
        if (TabOf(pane) is not { Document: { } document } tab)
        {
            return;
        }

        if (pane.Mode == EditorPaneMode.Pane)
        {
            pane.Mode = EditorPaneMode.Split;
        }

        if (!ReferenceEquals(_active, tab))
        {
            Activate(tab);
        }

        var documentLine = document.GetLineByNumber(Math.Clamp(line + 1, 1, document.LineCount));
        Editor.CaretOffset = documentLine.Offset;
        BringCaretToView(); // the editor may just have appeared (from "Просмотр" to "Рядом")
        Editor.Focus();
    }

    private void OnPaneModeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string tag } && Enum.TryParse<EditorPaneMode>(tag, out var mode) &&
            _active?.Pane is { } pane)
        {
            pane.Mode = mode;
        }

        ApplyPaneLayout(); // a toggle button unchecks itself when clicked again: put the marks back
    }

    /// <summary>Lays out the code and the pane of the active tab (called from <see cref="UpdateView"/>).</summary>
    private void ApplyPaneLayout()
    {
        var pane = _active is { Kind: TabKind.File } ? _active.Pane : null;
        var mode = pane?.Mode ?? EditorPaneMode.Code;

        PaneModeBar.IsVisible = pane is not null;
        PaneModeCode.IsChecked = mode == EditorPaneMode.Code;
        PaneModeSplit.IsChecked = mode == EditorPaneMode.Split;
        PaneModePane.IsChecked = mode == EditorPaneMode.Pane;
        if (pane is not null)
        {
            ToolTip.SetTip(PaneModeSplit, L.T("panes.split", "Code and {0} side by side", pane.Title.ToLowerInvariant()));
            ToolTip.SetTip(PaneModePane, L.T("panes.only", "{0} instead of code", pane.Title));
            PaneModePane.Content = pane.Title; // "Preview" for Markdown, "Table" for CSV
        }

        var columns = CodeGrid.ColumnDefinitions;
        if (_layoutIsSplit && mode != EditorPaneMode.Split)
        {
            // Remember where the splitter was.
            _splitCodeWidth = columns[0].Width;
            _splitPaneWidth = columns[2].Width;
        }

        _layoutIsSplit = mode == EditorPaneMode.Split;
        var star = new GridLength(1, GridUnitType.Star);
        (columns[0].Width, columns[1].Width, columns[2].Width) = mode switch
        {
            EditorPaneMode.Split => (_splitCodeWidth, new GridLength(PaneSplitterWidth), _splitPaneWidth),
            EditorPaneMode.Pane => (new GridLength(0), new GridLength(0), star),
            _ => (star, new GridLength(0), new GridLength(0)),
        };

        Editor.IsVisible = mode != EditorPaneMode.Pane;
        if (_view.Minimap is { } minimap)
        {
            minimap.IsVisible = EditorPrefs.Minimap && Editor.IsVisible; // not over the table or the preview
        }

        PaneSplitter.IsVisible = mode == EditorPaneMode.Split;
        PaneHost.IsVisible = mode != EditorPaneMode.Code;
        if (mode == EditorPaneMode.Pane && FindBar.IsVisible)
        {
            CloseFind();
        }

        var shown = mode == EditorPaneMode.Code ? null : pane;
        var content = shown?.Content;
        if (!ReferenceEquals(PaneContent.Content, content))
        {
            PaneContent.Content = content;
        }

        if (!ReferenceEquals(_shownPane, shown))
        {
            var old = _shownPane;
            _shownPane = shown;
            old?.SetShown(false);
            shown?.SetShown(true);
        }

        if (shown is { Mode: EditorPaneMode.Split })
        {
            // After the layout pass, so the editor has its new size and scroll position.
            Dispatcher.UIThread.Post(ReportEditorScroll, DispatcherPriority.Background);
        }
    }

    /// <summary>Tells a pane shown next to the code which line is at the top of the editor.</summary>
    private void ReportEditorScroll()
    {
        if (_shownPane is not { Mode: EditorPaneMode.Split } pane || !Editor.IsVisible)
        {
            return;
        }

        var view = Editor.TextArea.TextView;
        if (view.Document is null)
        {
            return;
        }

        var y = view.ScrollOffset.Y;
        var line = view.GetDocumentLineByVisualTop(y);
        if (line is null)
        {
            return;
        }

        var top = view.GetVisualTopByDocumentLine(line.LineNumber);
        var height = line.NextLine is { } next
            ? view.GetVisualTopByDocumentLine(next.LineNumber) - top
            : view.DefaultLineHeight;
        var fraction = height > 0 ? Math.Clamp((y - top) / height, 0, 1) : 0;
        pane.RaiseScrolled(line.LineNumber - 1 + fraction);
    }
}
