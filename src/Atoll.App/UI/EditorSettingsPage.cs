using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Settings;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>
/// "Настройки → Редактор": font, size, indentation, wrapping, whitespace, current line, ruler, auto-save.
/// Every change applies at once (<paramref name="changed"/>), nothing needs a restart.
/// </summary>
public sealed class EditorSettingsPage : UserControl
{
    private readonly EditorSettings _prefs;
    private readonly Action _changed;
    private readonly StackPanel _content = new();

    private readonly Func<Task<long>> _historySize;
    private readonly Func<Task> _clearHistory;
    private readonly Action _pruneHistory;

    /// <param name="historySize">What the history of files takes on the disk.</param>
    /// <param name="pruneHistory">Called when versions are to be kept for fewer days.</param>
    public EditorSettingsPage(EditorSettings prefs, Action changed, Func<Task<long>> historySize, Func<Task> clearHistory, Action pruneHistory)
    {
        _historySize = historySize;
        _clearHistory = clearHistory;
        _pruneHistory = pruneHistory;
        _prefs = prefs;
        _changed = changed;
        Content = SettingsParts.Page(SettingsParts.Head(L.T("settings.editor", "Editor"),
            L.T("editorPage.intro", "Applied at once. Indentation found in the file itself wins over the default.")), _content);
        Refresh();
    }

    /// <summary>Rebuilds the page from the settings (after Ctrl+wheel, Alt+Z and the like).</summary>
    public void Refresh()
    {
        _content.Children.Clear();

        // ---- Font ----
        _content.Children.Add(SettingsParts.Group(L.T("editorPage.font", "FONT"), first: true));
        _content.Children.Add(Row(L.T("editorPage.font.family", "Family"), L.T("editorPage.font.family.hint", "Monospaced fonts installed on this computer."),
            SettingsParts.Choice(_prefs.FontFamily, () => InstalledFonts()
                .Select(font => (font, (FontFamily?)new FontFamily(font), (Action)(() => Set(p => p.FontFamily = font)))))));
        _content.Children.Add(Row(L.T("editorPage.size", "Size"), L.T("editorPage.size.hint", "Ctrl+mouse wheel, Ctrl+= and Ctrl+− in the editor; Ctrl+0 — 13."), SizeStepper()));

        // ---- Indentation ----
        _content.Children.Add(SettingsParts.Group(L.T("editorPage.indent", "DEFAULT INDENTATION")));
        _content.Children.Add(Row(L.T("editorPage.indent.char", "Character"), L.T("editorPage.indent.char.hint", "For new files and files without clear indentation."), Segments(new[]
        {
            (L.T("editorPage.indent.spaces", "Spaces"), _prefs.InsertSpaces, (Action)(() => Set(p => p.InsertSpaces = true))),
            (L.T("editorPage.indent.tabs", "Tabs"), !_prefs.InsertSpaces, () => Set(p => p.InsertSpaces = false)),
        })));
        _content.Children.Add(Row(L.T("editorPage.indent.width", "Width"), null, Segments(EditorSettings.TabSizes
            .Select(n => ($"{n}", _prefs.TabSize == n, (Action)(() => Set(p => p.TabSize = n)))).ToList())));

        _content.Children.Add(Row(L.T("editorPage.editorConfig", "Follow .editorconfig"),
            L.T("editorPage.editorConfig.hint", "The project's own rules win over the file's text and these defaults: indentation at once, spaces at line ends and the last line break on Ctrl+S, encoding and line endings in new files."),
            Toggle(_prefs.EditorConfig, v => Set(p => p.EditorConfig = v))));

        // ---- View ----
        _content.Children.Add(SettingsParts.Group(L.T("editorPage.view", "VIEW")));
        _content.Children.Add(Row(L.T("editorPage.wordWrap", "Wrap long lines"), L.T("editorPage.wordWrap.hint", "Alt+Z in the editor."), Toggle(_prefs.WordWrap, v => Set(p => p.WordWrap = v))));
        _content.Children.Add(Row(L.T("editorPage.whitespace", "Show spaces and tabs"), L.T("editorPage.whitespace.hint", "Dots and arrows in place of invisible characters."), Toggle(_prefs.ShowWhitespace, v => Set(p => p.ShowWhitespace = v))));
        _content.Children.Add(Row(L.T("editorPage.currentLine", "Highlight the line with the cursor"), null, Toggle(_prefs.HighlightCurrentLine, v => Set(p => p.HighlightCurrentLine = v))));
        _content.Children.Add(Row(L.T("editorPage.semantic", "Colors from the language server"),
            L.T("editorPage.semantic.hint", "Types, functions and constants get their color everywhere they are used, not only where the text alone shows it. For TypeScript, Python, C# and C++."),
            Toggle(_prefs.SemanticColors, v => Set(p => p.SemanticColors = v))));
        _content.Children.Add(Row(L.T("editorPage.parameterHints", "Names of parameters in calls"),
            L.T("editorPage.parameterHints.hint", "Small text inside the line, not a part of the file: resize(width: 100). “Values” — only before numbers, strings, true and null."),
            Segments(new[]
            {
                (L.T("editorPage.parameterHints.off", "Off"), _prefs.ParameterHints == ParameterHints.Off, (Action)(() => Set(p => p.ParameterHints = ParameterHints.Off))),
                (L.T("editorPage.parameterHints.literals", "Values"), _prefs.ParameterHints == ParameterHints.Literals, () => Set(p => p.ParameterHints = ParameterHints.Literals)),
                (L.T("editorPage.parameterHints.all", "All"), _prefs.ParameterHints == ParameterHints.All, () => Set(p => p.ParameterHints = ParameterHints.All)),
            })));
        _content.Children.Add(Row(L.T("editorPage.typeHints", "Types left out in the code"),
            L.T("editorPage.typeHints.hint", "The types of variables and results where they are not written, values of enum members."),
            Toggle(_prefs.TypeHints, v => Set(p => p.TypeHints = v))));
        _content.Children.Add(Row(L.T("editorPage.minimap", "Minimap"), L.T("editorPage.minimap.hint", "A small picture of the file to the right of the code; a click or a drag scrolls."),
            Toggle(_prefs.Minimap, v => Set(p => p.Minimap = v))));
        _content.Children.Add(Row(L.T("editorPage.ruler", "Ruler"), L.T("editorPage.ruler.hint", "A vertical line at this column — the line length limit."), Segments(EditorSettings.Rulers
            .Select(n => (n == 0 ? L.T("editorPage.ruler.none", "None") : $"{n}", _prefs.Ruler == n, (Action)(() => Set(p => p.Ruler = n)))).ToList())));

        // ---- Saving ----
        _content.Children.Add(SettingsParts.Group(L.T("editorPage.saving", "SAVING")));
        _content.Children.Add(Row(L.T("editorPage.autoSave", "Auto save"),
            L.T("editorPage.autoSave.hint", "No formatting on save. Careful with “Upload to the server on save”: every auto save goes to the server."),
            Segments(new[]
            {
                (L.T("editorPage.autoSave.off", "Off"), _prefs.AutoSave == AutoSaveMode.Off, (Action)(() => Set(p => p.AutoSave = AutoSaveMode.Off))),
                (L.T("editorPage.autoSave.delay", "After {0} s", _prefs.AutoSaveDelaySeconds), _prefs.AutoSave == AutoSaveMode.AfterDelay, () => Set(p => p.AutoSave = AutoSaveMode.AfterDelay)),
                (L.T("editorPage.autoSave.focus", "When leaving the window"), _prefs.AutoSave == AutoSaveMode.OnFocusLost, () => Set(p => p.AutoSave = AutoSaveMode.OnFocusLost)),
            })));

        // ---- History ----
        _content.Children.Add(SettingsParts.Group(L.T("editorPage.history", "FILE HISTORY")));
        _content.Children.Add(Row(L.T("editorPage.history.keep", "Keep earlier versions of files"),
            L.T("editorPage.history.keep.hint", "To bring a text back without Git: “File History” in the menu of a tab or a file. Kept on this computer only, outside the project. Files with keys and passwords (.env, .pem and the like) are left out."),
            Toggle(_prefs.FileHistory, v => Set(p => p.FileHistory = v))));
        _content.Children.Add(Row(L.T("editorPage.history.days", "For how long"), L.T("editorPage.history.days.hint", "At most 200 MB: then the oldest versions go first."), Segments(EditorSettings.HistoryDays
            .Select(n => (L.Plural("editorPage.history.daysCount", n, "{0} day", "{0} days"), _prefs.FileHistoryDays == n, (Action)(() =>
            {
                Set(p => p.FileHistoryDays = n);
                _pruneHistory();
            }))).ToList())));
        var size = new TextBlock();
        var clear = new Button { Content = L.T("editorPage.history.clear", "Clear the History…"), Classes = { "small" } };
        clear.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window window && await new ConfirmDialog(L.T("editorPage.history.clear.title", "Clear the History?"),
                    L.T("editorPage.history.clear.text", "Earlier versions of all files will be deleted. The files themselves do not change. This cannot be undone."),
                    L.T("editorPage.history.clear.button", "Clear"), null).ShowDialog<ConfirmResult>(window) == ConfirmResult.Save)
            {
                await _clearHistory();
                await ShowSizeAsync(size);
            }
        };
        _content.Children.Add(SettingsParts.Row(size, clear, L.T("editorPage.history.clear", "Clear the History…")));
        _ = ShowSizeAsync(size);
    }

    private async Task ShowSizeAsync(TextBlock text)
    {
        var bytes = await _historySize();
        text.Text = L.T("editorPage.history.size", "Takes {0}", bytes == 0 ? L.T("size.kb", "{0} KB", 0) : HistoryRows.Size(bytes));
    }

    private void Set(Action<EditorSettings> change)
    {
        change(_prefs);
        _changed();
        Refresh();
    }

    /// <summary>Known monospaced fonts that are installed, and the chosen one even if it is not in the list.</summary>
    private IEnumerable<string> InstalledFonts()
    {
        var installed = new HashSet<string>(FontManager.Current.SystemFonts.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        var list = EditorSettings.KnownMonospaceFonts.Where(installed.Contains).ToList();
        if (!list.Contains(_prefs.FontFamily, StringComparer.OrdinalIgnoreCase))
        {
            list.Insert(0, _prefs.FontFamily);
        }

        return list;
    }

    private Control SizeStepper()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var minus = new Button { Content = "−", Width = 32 };
        minus.Classes.Add("segment");
        minus.Click += (_, _) => Set(p => p.FontSize = p.Zoomed(-1));
        var plus = new Button { Content = "+", Width = 32 };
        plus.Classes.Add("segment");
        plus.Click += (_, _) => Set(p => p.FontSize = p.Zoomed(+1));
        panel.Children.Add(minus);
        panel.Children.Add(new TextBlock { Text = $"{_prefs.FontSize:0}", MinWidth = 28, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(plus);
        return panel;
    }

    private static Control Segments(IReadOnlyList<(string Title, bool Selected, Action Click)> items) => SettingsParts.Segments(items);

    private static Control Toggle(bool value, Action<bool> set) => SettingsParts.Toggle(value, set);

    private static Control Row(string title, string? hint, Control control) => SettingsParts.Row(title, hint, control);
}
