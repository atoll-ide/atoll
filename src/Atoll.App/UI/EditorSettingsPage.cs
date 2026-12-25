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
    private readonly StackPanel _content = new() { MaxWidth = 720, Margin = new Thickness(28, 22, 28, 28), Spacing = 4 };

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
        Content = new ScrollViewer { Content = _content };
        Refresh();
    }

    /// <summary>Rebuilds the page from the settings (after Ctrl+wheel, Alt+Z and the like).</summary>
    public void Refresh()
    {
        _content.Children.Clear();
        _content.Children.Add(new TextBlock { Text = L.T("editorPage.title", "Editor"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6) }.WithFontSize(UiFont.Title));
        var intro = Caption(L.T("editorPage.intro", "Applied at once. Indentation found in the file itself wins over the default."));
        intro.Margin = new Thickness(0, 0, 0, 12);
        _content.Children.Add(intro);

        // ---- Font ----
        _content.Children.Add(Header(L.T("editorPage.font", "FONT")));
        var fonts = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var font in InstalledFonts())
        {
            var button = Segment(font, font == _prefs.FontFamily, () => Set(p => p.FontFamily = font));
            button.FontFamily = new FontFamily(font);
            button.Margin = new Thickness(0, 0, 4, 4);
            fonts.Children.Add(button);
        }

        _content.Children.Add(fonts);
        _content.Children.Add(Row(L.T("editorPage.size", "Size"), L.T("editorPage.size.hint", "Ctrl+mouse wheel, Ctrl+= and Ctrl+− in the editor; Ctrl+0 — 13."), SizeStepper()));

        // ---- Indentation ----
        _content.Children.Add(Header(L.T("editorPage.indent", "DEFAULT INDENTATION"), top: 14));
        _content.Children.Add(Row(L.T("editorPage.indent.char", "Character"), L.T("editorPage.indent.char.hint", "For new files and files without clear indentation."), Segments(new[]
        {
            (L.T("editorPage.indent.spaces", "Spaces"), _prefs.InsertSpaces, (Action)(() => Set(p => p.InsertSpaces = true))),
            (L.T("editorPage.indent.tabs", "Tabs"), !_prefs.InsertSpaces, () => Set(p => p.InsertSpaces = false)),
        })));
        _content.Children.Add(Row(L.T("editorPage.indent.width", "Width"), null, Segments(EditorSettings.TabSizes
            .Select(n => ($"{n}", _prefs.TabSize == n, (Action)(() => Set(p => p.TabSize = n)))).ToList())));

        // ---- View ----
        _content.Children.Add(Header(L.T("editorPage.view", "VIEW"), top: 14));
        _content.Children.Add(Row(L.T("editorPage.wordWrap", "Wrap long lines"), L.T("editorPage.wordWrap.hint", "Alt+Z in the editor."), Toggle(_prefs.WordWrap, v => Set(p => p.WordWrap = v))));
        _content.Children.Add(Row(L.T("editorPage.whitespace", "Show spaces and tabs"), L.T("editorPage.whitespace.hint", "Dots and arrows in place of invisible characters."), Toggle(_prefs.ShowWhitespace, v => Set(p => p.ShowWhitespace = v))));
        _content.Children.Add(Row(L.T("editorPage.currentLine", "Highlight the line with the cursor"), null, Toggle(_prefs.HighlightCurrentLine, v => Set(p => p.HighlightCurrentLine = v))));
        _content.Children.Add(Row(L.T("editorPage.minimap", "Minimap"), L.T("editorPage.minimap.hint", "A small picture of the file to the right of the code; a click or a drag scrolls."),
            Toggle(_prefs.Minimap, v => Set(p => p.Minimap = v))));
        _content.Children.Add(Row(L.T("editorPage.ruler", "Ruler"), L.T("editorPage.ruler.hint", "A vertical line at this column — the line length limit."), Segments(EditorSettings.Rulers
            .Select(n => (n == 0 ? L.T("editorPage.ruler.none", "None") : $"{n}", _prefs.Ruler == n, (Action)(() => Set(p => p.Ruler = n)))).ToList())));

        // ---- Saving ----
        _content.Children.Add(Header(L.T("editorPage.saving", "SAVING"), top: 14));
        _content.Children.Add(Row(L.T("editorPage.autoSave", "Auto save"),
            L.T("editorPage.autoSave.hint", "No formatting on save. Careful with “Upload to the server on save”: every auto save goes to the server."),
            Segments(new[]
            {
                (L.T("editorPage.autoSave.off", "Off"), _prefs.AutoSave == AutoSaveMode.Off, (Action)(() => Set(p => p.AutoSave = AutoSaveMode.Off))),
                (L.T("editorPage.autoSave.delay", "After {0} s", _prefs.AutoSaveDelaySeconds), _prefs.AutoSave == AutoSaveMode.AfterDelay, () => Set(p => p.AutoSave = AutoSaveMode.AfterDelay)),
                (L.T("editorPage.autoSave.focus", "When leaving the window"), _prefs.AutoSave == AutoSaveMode.OnFocusLost, () => Set(p => p.AutoSave = AutoSaveMode.OnFocusLost)),
            })));

        // ---- History ----
        _content.Children.Add(Header(L.T("editorPage.history", "FILE HISTORY"), top: 14));
        _content.Children.Add(Row(L.T("editorPage.history.keep", "Keep earlier versions of files"),
            L.T("editorPage.history.keep.hint", "To bring a text back without Git: “File History” in the menu of a tab or a file. Kept on this computer only, outside the project. Files with keys and passwords (.env, .pem and the like) are left out."),
            Toggle(_prefs.FileHistory, v => Set(p => p.FileHistory = v))));
        _content.Children.Add(Row(L.T("editorPage.history.days", "For how long"), L.T("editorPage.history.days.hint", "At most 200 MB: then the oldest versions go first."), Segments(EditorSettings.HistoryDays
            .Select(n => (L.Plural("editorPage.history.daysCount", n, "{0} day", "{0} days"), _prefs.FileHistoryDays == n, (Action)(() =>
            {
                Set(p => p.FileHistoryDays = n);
                _pruneHistory();
            }))).ToList())));
        var size = Caption("");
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
        _content.Children.Add(new SideBySide(size, clear, minMain: 200) { Margin = new Thickness(0, 6, 0, 6) });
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

    private static Control Segments(IReadOnlyList<(string Title, bool Selected, Action Click)> items)
    {
        var panel = new WrapPanel { ItemSpacing = 4, LineSpacing = 4 };
        foreach (var (title, selected, click) in items)
        {
            panel.Children.Add(Segment(title, selected, click));
        }

        return panel;
    }

    private static Button Segment(string title, bool selected, Action click)
    {
        var button = new Button { Content = title };
        button.Classes.Add("segment");
        button.Classes.Set("selected", selected);
        button.Click += (_, _) => click();
        return button;
    }

    private static Control Toggle(bool value, Action<bool> set)
    {
        var toggle = IdeSwitch.Create(value, "");
        toggle.IsCheckedChanged += (_, _) => set(toggle.IsChecked == true);
        return toggle;
    }

    private static Control Row(string title, string? caption, Control control)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (caption is not null)
        {
            text.Children.Add(Caption(caption));
        }

        control.VerticalAlignment = VerticalAlignment.Center;
        if (control is ToggleSwitch)
        {
            Avalonia.Automation.AutomationProperties.SetName(control, title);
        }

        return new SideBySide(text, control, minMain: 200) { Margin = new Thickness(0, 6, 0, 6) };
    }

    private static TextBlock Header(string text, double top = 0) =>
        new() { Text = text, Classes = { "header" }, Margin = new Thickness(0, top, 0, 6) };

    private static TextBlock Caption(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.Classes.Add("caption");
        return block;
    }
}
