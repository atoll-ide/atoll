using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Atoll.App.Editor;
using Atoll.Core.Files;
using Atoll.Core.Editing;
using Atoll.Core.Settings;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// The editor's settings ("Настройки → Редактор"): font and size (also Ctrl+wheel, Ctrl+= / Ctrl+- / Ctrl+0),
/// wrapping (Alt+Z), default indentation, whitespace, current line, ruler and auto-save.
/// </summary>
public partial class MainWindow
{
    private DispatcherTimer? _autoSaveTimer;
    private bool _autoSaving;

    private EditorSettings EditorPrefs => _settings.Editor;

    /// <summary>Indentation for files whose own indentation cannot be detected.</summary>
    private IndentStyle DefaultIndent => new(!EditorPrefs.InsertSpaces, EditorPrefs.TabSize);

    private void InitEditorSettings()
    {
        Deactivated += (_, _) =>
        {
            if (EditorPrefs.AutoSave == AutoSaveMode.OnFocusLost)
            {
                _ = AutoSaveAsync();
            }
        };

        Command("editor.wordWrap", L.T("command.editor.wordWrap", "Word Wrap: On / Off"), "Alt+Z", ToggleWordWrap);
        Command("editor.zoomIn", L.T("command.editor.zoomIn", "Editor: Larger Font"), "Ctrl+=|Ctrl+Num+", () => ZoomEditor(+1));
        Command("editor.zoomOut", L.T("command.editor.zoomOut", "Editor: Smaller Font"), "Ctrl+-|Ctrl+Num-", () => ZoomEditor(-1));
        Command("editor.zoomReset", L.T("command.editor.zoomReset", "Editor: Normal Font Size"), "Ctrl+0|Ctrl+Num0", ResetEditorZoom);

        ApplyEditorSettings();
    }

    /// <summary>The settings on every editor; called on start and after every change in the settings page.</summary>
    private void ApplyEditorSettings()
    {
        _history.Enabled = EditorPrefs.FileHistory;
        ForEachGroup(ApplyEditorSettingsToView);
        _ = RefreshEditorConfigAsync();
    }

    /// <summary>Narrower than this, the code needs the minimap's room more.</summary>
    private const double MinWidthForMinimap = 480;

    /// <summary>The minimap of the focused half: turned on, over code (not a table or a preview) and with room for it.</summary>
    private void UpdateMinimap()
    {
        if (_view.Minimap is not { Parent: Avalonia.Controls.Control host } minimap)
        {
            return;
        }

        var shown = EditorPrefs.Minimap && (host.Bounds.Width <= 0 || host.Bounds.Width >= MinWidthForMinimap);
        minimap.IsVisible = shown && Editor.IsVisible;
        // One position marker, not two that disagree: with the minimap it is the scroll bar (the wheel still scrolls).
        Editor.VerticalScrollBarVisibility = shown
            ? Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden
            : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
    }

    /// <summary>The editor settings on the focused half's editor.</summary>
    private void ApplyEditorSettingsToView()
    {
        var prefs = EditorPrefs;
        Editor.FontFamily = new FontFamily(prefs.FontFamilyList);
        Editor.FontSize = prefs.FontSize;
        Editor.WordWrap = prefs.WordWrap;
        Editor.Options.ShowSpaces = prefs.ShowWhitespace;
        Editor.Options.ShowTabs = prefs.ShowWhitespace;
        Editor.Options.HighlightCurrentLine = prefs.HighlightCurrentLine;
        UpdateMinimap();
        ShowSemantics();
        ShowInlayHints();
        Editor.Options.ShowColumnRulers = prefs.Ruler > 0;
        // No columns at all when the ruler is off: AvaloniaEdit 12.0.0 hands the positions to the ruler again
        // whenever its pen changes (every theme change) without looking at ShowColumnRulers, and its default
        // position is column 80 — a line nobody asked for.
        Editor.Options.ColumnRulerPositions = prefs.Ruler > 0 ? new[] { prefs.Ruler } : Array.Empty<int>();

        ApplyEditorSettingsBrushes();
        UpdateAutoSaveTimer();
    }

    /// <summary>Theme colors of the current line, whitespace marks and the ruler (called with the other editor brushes).</summary>
    private void ApplyEditorSettingsBrushes()
    {
        if (_palette is not { } p)
        {
            return;
        }

        var view = Editor.TextArea.TextView;
        view.CurrentLineBackground = new SolidColorBrush(p.Surface2, 0.55);
        view.CurrentLineBorder = new Pen(Brushes.Transparent, 0); // null brings back AvaloniaEdit's default frame
        view.NonPrintableCharacterBrush = new SolidColorBrush(p.TextMuted, 0.6);
        view.ColumnRulerPen = new Pen(new SolidColorBrush(p.Border), 1);
        ApplyInlayHintBrushes(p);
        _view.LongLines.Foreground = new SolidColorBrush(p.TextMuted);
        view.Redraw();
    }

    private void SaveEditorSettings()
    {
        EditorPrefs.Normalize();
        SettingsStore.Save(_settings);
    }

    // ---------- Zoom and wrapping ----------

    private void OnEditorWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Delta.Y == 0)
        {
            return;
        }

        e.Handled = true;
        ZoomEditor(e.Delta.Y > 0 ? 1 : -1);
    }

    private void ZoomEditor(int steps)
    {
        var size = EditorPrefs.Zoomed(steps);
        if (size == EditorPrefs.FontSize)
        {
            return;
        }

        EditorPrefs.FontSize = size;
        ForEachGroup(() => Editor.FontSize = size);
        StatusText.Text = L.T("editor.fontSize", "Editor font size: {0:0} · Ctrl+0 — back to {1:0}", size, EditorSettings.DefaultFontSize);
        SaveEditorSettings();
        _editorSettingsPage?.Refresh();
    }

    private void ResetEditorZoom()
    {
        EditorPrefs.FontSize = EditorSettings.DefaultFontSize;
        ForEachGroup(() => Editor.FontSize = EditorSettings.DefaultFontSize);
        StatusText.Text = L.T("editor.fontSizeReset", "Editor font size: {0:0}", EditorSettings.DefaultFontSize);
        SaveEditorSettings();
        _editorSettingsPage?.Refresh();
    }

    private void ToggleWordWrap()
    {
        EditorPrefs.WordWrap = !EditorPrefs.WordWrap;
        ForEachGroup(() => Editor.WordWrap = EditorPrefs.WordWrap);
        StatusText.Text = EditorPrefs.WordWrap ? L.T("editor.wordWrapOn", "Word wrap on (Alt+Z)") : L.T("editor.wordWrapOff", "Word wrap off (Alt+Z)");
        SaveEditorSettings();
        _editorSettingsPage?.Refresh();
    }

    // ---------- Auto-save ----------

    private void UpdateAutoSaveTimer()
    {
        if (EditorPrefs.AutoSave != AutoSaveMode.AfterDelay)
        {
            _autoSaveTimer?.Stop();
            return;
        }

        _autoSaveTimer ??= new DispatcherTimer();
        _autoSaveTimer.Interval = TimeSpan.FromSeconds(EditorPrefs.AutoSaveDelaySeconds);
        _autoSaveTimer.Tick -= OnAutoSaveTick;
        _autoSaveTimer.Tick += OnAutoSaveTick;
    }

    /// <summary>Every edit restarts the countdown: files are saved once typing pauses.</summary>
    private void ScheduleAutoSave()
    {
        if (EditorPrefs.AutoSave != AutoSaveMode.AfterDelay || _autoSaveTimer is null)
        {
            return;
        }

        _autoSaveTimer.Stop();
        _autoSaveTimer.Start();
    }

    private void OnAutoSaveTick(object? sender, EventArgs e)
    {
        _autoSaveTimer?.Stop();
        _ = AutoSaveAsync();
    }

    /// <summary>
    /// Saves changed files that have a path, quietly: no formatting (it would move the text under the
    /// cursor while typing), no question on errors (the status bar says it).
    /// </summary>
    private async Task AutoSaveAsync()
    {
        if (_autoSaving)
        {
            return;
        }

        _autoSaving = true;
        try
        {
            foreach (var tab in OnePerFile(_tabs.Where(t => t is { IsDirty: true, Kind: TabKind.File, FilePath: not null })).ToList())
            {
                await SaveAsync(tab, formatFirst: false, VersionKind.AutoSaved);
            }
        }
        finally
        {
            _autoSaving = false;
        }
    }
}
