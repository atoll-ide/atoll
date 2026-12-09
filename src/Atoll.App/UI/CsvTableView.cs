using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Files;
using Atoll.Core.Localization;

namespace Atoll.App.UI;

/// <summary>
/// A CSV/TSV file as a table: the first row as a header that stays on top, row numbers, columns as wide as their
/// content (within limits). Rows are a virtualized list — only those on screen exist — so a file of a hundred
/// thousand rows opens as fast as a short one. A double click shows the row in the code.
/// </summary>
public sealed class CsvTableView : DockPanel
{
    private const double CharWidth = 7.2;
    private const double MinColumn = 48;
    private const double MaxColumn = 320;
    private const double NumberColumn = 56;

    private readonly TextBlock _caption = new() { Margin = new Thickness(12, 6, 12, 6), TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _header = new() { Orientation = Orientation.Horizontal };
    private readonly ListBox _rows = new() { Background = Brushes.Transparent };
    private readonly DockPanel _sheet = new();
    private readonly Action<int> _reveal;
    private double[] _widths = [];
    private DelimitedTable? _table;

    private sealed record Row(int Number, string[] Cells, int Line);

    public CsvTableView(Action<int> reveal)
    {
        _reveal = reveal;
        _caption.Classes.Add("caption");
        // Compact rows without the list's own padding, so the cells stand under the header.
        _rows.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x))
        {
            Setters =
            {
                new Avalonia.Styling.Setter(ListBoxItem.PaddingProperty, new Thickness(0, 2)),
                new Avalonia.Styling.Setter(MinHeightProperty, 0.0),
            },
        });
        DockPanel.SetDock(_caption, Dock.Top);
        Children.Add(_caption);

        var headerBorder = new Border { Child = _header, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 4) };
        headerBorder.Bind(Border.BorderBrushProperty, headerBorder.GetResourceObservable("Ide.Border"));
        DockPanel.SetDock(headerBorder, Dock.Top);
        _sheet.Children.Add(headerBorder);
        _sheet.Children.Add(_rows);
        _sheet.HorizontalAlignment = HorizontalAlignment.Left;

        // Wide tables scroll sideways as a whole (header and rows together); the rows scroll down by themselves.
        Children.Add(new ScrollViewer
        {
            Content = _sheet,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });

        _rows.DoubleTapped += (_, _) =>
        {
            if (_rows.SelectedItem is Row row)
            {
                _reveal(row.Line);
            }
        };
    }

    public void Show(DelimitedTable table)
    {
        _table = table;
        var dataRows = Math.Max(0, table.Rows.Count - 1);
        var delimiter = table.Delimiter switch { '\t' => L.T("csv.tab", "tab"), ';' => ";", _ => "," };
        _caption.Text = L.Plural("csv.summary", dataRows, "{0} row · {1} columns · delimiter {2}", "{0} rows · {1} columns · delimiter {2}", table.Columns, delimiter)
                        + (table.Truncated ? L.T("csv.truncated", " · only the first {0:N0} rows are shown", dataRows) : "");

        // Widths from the header and the first rows: enough to read, not wider than MaxColumn.
        _widths = new double[table.Columns];
        var header = true;
        foreach (var cells in table.Rows.Take(300))
        {
            for (var c = 0; c < cells.Length; c++)
            {
                // The header is bold: a little wider per character.
                var perChar = header ? CharWidth * 1.15 : CharWidth;
                _widths[c] = Math.Max(_widths[c], Math.Clamp(Single(cells[c]).Length * perChar + 20, MinColumn, MaxColumn));
            }

            header = false;
        }

        _sheet.Width = NumberColumn + _widths.Sum() + 24;
        _header.Children.Clear();
        _header.Children.Add(Cell("", NumberColumn, true));
        var head = table.Rows.Count > 0 ? table.Rows[0] : [];
        for (var c = 0; c < table.Columns; c++)
        {
            _header.Children.Add(Cell(c < head.Length ? head[c] : "", _widths[c], true));
        }

        var lines = table.RowLines;
        _rows.ItemTemplate = new FuncDataTemplate<Row>((row, _) => RowControl(row), supportsRecycling: false);
        _rows.ItemsSource = Enumerable.Range(1, dataRows)
            .Select(i => new Row(i, table.Rows[i], i < lines.Count ? lines[i] : 0))
            .ToList();
    }

    private Control RowControl(Row? row)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        if (row is null)
        {
            return panel;
        }

        var number = Cell(row.Number.ToString(), NumberColumn, false);
        number.Classes.Add("caption");
        panel.Children.Add(number);
        for (var c = 0; c < _widths.Length; c++)
        {
            panel.Children.Add(Cell(c < row.Cells.Length ? row.Cells[c] : "", _widths[c], false));
        }

        return panel;
    }

    private static TextBlock Cell(string text, double width, bool header) => new()
    {
        Text = Single(text),
        Width = width,
        Padding = new Thickness(8, 1),
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
        FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
    };

    /// <summary>A field on one line: its line breaks shown as ⏎.</summary>
    private static string Single(string text) => text.Contains('\n') || text.Contains('\r')
        ? text.Replace("\r\n", " ⏎ ").Replace('\n', '⏎').Replace('\r', '⏎')
        : text;
}
