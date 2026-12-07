using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Settings;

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

    public EditorSettingsPage(EditorSettings prefs, Action changed)
    {
        _prefs = prefs;
        _changed = changed;
        Content = new ScrollViewer { Content = _content };
        Refresh();
    }

    /// <summary>Rebuilds the page from the settings (after Ctrl+wheel, Alt+Z and the like).</summary>
    public void Refresh()
    {
        _content.Children.Clear();
        _content.Children.Add(new TextBlock { Text = "Редактор", FontSize = 18, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        var intro = Caption("Применяется сразу. Отступы, найденные в самом файле, важнее отступов по умолчанию.");
        intro.Margin = new Thickness(0, 0, 0, 12);
        _content.Children.Add(intro);

        // ---- Font ----
        _content.Children.Add(Header("ШРИФТ"));
        var fonts = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var font in InstalledFonts())
        {
            var button = Segment(font, font == _prefs.FontFamily, () => Set(p => p.FontFamily = font));
            button.FontFamily = new FontFamily(font);
            button.Margin = new Thickness(0, 0, 4, 4);
            fonts.Children.Add(button);
        }

        _content.Children.Add(fonts);
        _content.Children.Add(Row("Размер", "Ctrl+колесо мыши, Ctrl+= и Ctrl+− в редакторе; Ctrl+0 — 13.", SizeStepper()));

        // ---- Indentation ----
        _content.Children.Add(Header("ОТСТУПЫ ПО УМОЛЧАНИЮ", top: 14));
        _content.Children.Add(Row("Символ", "Для новых файлов и файлов без явных отступов.", Segments(new[]
        {
            ("Пробелы", _prefs.InsertSpaces, (Action)(() => Set(p => p.InsertSpaces = true))),
            ("Табуляция", !_prefs.InsertSpaces, () => Set(p => p.InsertSpaces = false)),
        })));
        _content.Children.Add(Row("Ширина", null, Segments(EditorSettings.TabSizes
            .Select(n => ($"{n}", _prefs.TabSize == n, (Action)(() => Set(p => p.TabSize = n)))).ToList())));

        // ---- View ----
        _content.Children.Add(Header("ВИД", top: 14));
        _content.Children.Add(Row("Перенос длинных строк", "Alt+Z в редакторе.", Toggle(_prefs.WordWrap, v => Set(p => p.WordWrap = v))));
        _content.Children.Add(Row("Показывать пробелы и табуляцию", "Точки и стрелки на месте невидимых символов.", Toggle(_prefs.ShowWhitespace, v => Set(p => p.ShowWhitespace = v))));
        _content.Children.Add(Row("Подсвечивать строку с курсором", null, Toggle(_prefs.HighlightCurrentLine, v => Set(p => p.HighlightCurrentLine = v))));
        _content.Children.Add(Row("Линейка", "Вертикальная черта на этой колонке — граница длины строки.", Segments(EditorSettings.Rulers
            .Select(n => (n == 0 ? "Нет" : $"{n}", _prefs.Ruler == n, (Action)(() => Set(p => p.Ruler = n)))).ToList())));

        // ---- Saving ----
        _content.Children.Add(Header("СОХРАНЕНИЕ", top: 14));
        _content.Children.Add(Row("Автосохранение",
            "Без форматирования при сохранении. Осторожно с «Отправлять на сервер при сохранении»: каждое автосохранение уйдёт на сервер.",
            Segments(new[]
            {
                ("Выкл.", _prefs.AutoSave == AutoSaveMode.Off, (Action)(() => Set(p => p.AutoSave = AutoSaveMode.Off))),
                ($"Через {_prefs.AutoSaveDelaySeconds} с", _prefs.AutoSave == AutoSaveMode.AfterDelay, () => Set(p => p.AutoSave = AutoSaveMode.AfterDelay)),
                ("При уходе из окна", _prefs.AutoSave == AutoSaveMode.OnFocusLost, () => Set(p => p.AutoSave = AutoSaveMode.OnFocusLost)),
            })));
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
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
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
        var toggle = new ToggleButton { Content = value ? "Включено" : "Выключено", IsChecked = value, MinWidth = 104, HorizontalContentAlignment = HorizontalAlignment.Center };
        toggle.Classes.Add("chip");
        toggle.IsCheckedChanged += (_, _) => set(toggle.IsChecked == true);
        return toggle;
    }

    private static Control Row(string title, string? caption, Control control)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title });
        if (caption is not null)
        {
            text.Children.Add(Caption(caption));
        }

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 6, 0, 6) };
        row.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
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
