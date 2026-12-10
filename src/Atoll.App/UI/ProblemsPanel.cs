using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Localization;
using Atoll.Sdk;

namespace Atoll.App.UI;

/// <summary>One problem for the panel: where it is (line and column from 1) and what the language server says.</summary>
public sealed record Problem(string Path, int Line, int Column, DiagnosticSeverity Severity, string Message, string? Code, string Source);

/// <summary>
/// The Problems panel: errors and warnings of the open files, by file, errors first; a click goes to the place.
/// Language servers report problems for open files, so that is what it shows. At most <see cref="MaxRows"/> rows.
/// </summary>
public sealed class ProblemsPanel : DockPanel
{
    private const int MaxRows = 1000;

    private readonly Action<Problem> _open;
    private readonly TextBlock _summary = new() { Margin = new Thickness(12, 4, 12, 6), TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _rows = new() { Spacing = 1 };

    public ProblemsPanel(Action<Problem> open)
    {
        _open = open;
        _summary.Classes.Add("caption");
        DockPanel.SetDock(_summary, Dock.Top);
        Children.Add(_summary);
        Children.Add(new ScrollViewer { Content = _rows, Padding = new Thickness(4, 0, 4, 8) });
    }

    public void Show(IReadOnlyList<Problem> problems, string? root)
    {
        var errors = problems.Count(p => p.Severity == DiagnosticSeverity.Error);
        var warnings = problems.Count(p => p.Severity == DiagnosticSeverity.Warning);
        _summary.Text = problems.Count == 0
            ? L.T("problems.none", "No problems in the open files.")
            : L.Plural("problems.errors", errors, "{0} error", "{0} errors") + " · " + L.Plural("problems.warnings", warnings, "{0} warning", "{0} warnings")
              + (problems.Count > errors + warnings ? " · " + L.Plural("problems.other", problems.Count - errors - warnings, "{0} hint", "{0} hints") : "");

        _rows.Children.Clear();
        var shown = 0;
        foreach (var file in problems.GroupBy(p => p.Path).OrderBy(g => g.Min(p => p.Severity)).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var header = new TextBlock
            {
                Text = Path.GetFileName(file.Key) + "  " + Relative(file.Key, root),
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(8, shown == 0 ? 2 : 10, 8, 2),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTip.SetTip(header, file.Key);
            _rows.Children.Add(header);

            foreach (var problem in file.OrderBy(p => p.Severity).ThenBy(p => p.Line).ThenBy(p => p.Column))
            {
                if (++shown > MaxRows)
                {
                    _rows.Children.Add(new TextBlock { Text = L.T("problems.more", "… and more: fix these first"), Margin = new Thickness(12, 6), Classes = { "caption" } });
                    return;
                }

                _rows.Children.Add(Row(problem));
            }
        }
    }

    private Control Row(Problem problem)
    {
        // The severity as a drawn icon: an error, a warning, anything else (information, a hint).
        var mark = problem.Severity switch
        {
            DiagnosticSeverity.Error when this.TryFindResource("Ide.Error", out var error) && error is IBrush brush =>
                Atoll.Sdk.UI.Icons.View(Atoll.Sdk.UI.Icons.Error, 13, brush),
            DiagnosticSeverity.Warning => Atoll.Sdk.UI.Icons.View(Atoll.Sdk.UI.Icons.Warning, 13, new SolidColorBrush(Color.Parse("#D9A43B"))),
            _ => Atoll.Sdk.UI.Icons.View(Atoll.Sdk.UI.Icons.Info, 13),
        };
        mark.VerticalAlignment = VerticalAlignment.Top;
        mark.Margin = new Thickness(0, 2, 8, 0);

        var text = new StackPanel { Spacing = 1 };
        text.Children.Add(new TextBlock { Text = problem.Message, TextWrapping = TextWrapping.Wrap, MaxHeight = 60 });
        var where = new TextBlock
        {
            Text = L.T("problems.where", "line {0}, column {1}", problem.Line, problem.Column)
                   + (problem.Code is { Length: > 0 } code ? $" · {code}" : "") + $" · {problem.Source}",
        };
        where.Classes.Add("caption");
        text.Children.Add(where);

        var row = new DockPanel { Margin = new Thickness(8, 3, 8, 3), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);
        row.Children.Add(text);
        row.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
            {
                _open(problem);
            }
        };
        return row;
    }

    private static string Relative(string path, string? root)
    {
        var folder = Path.GetDirectoryName(path) ?? "";
        if (root is null || !folder.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return folder;
        }

        var relative = Path.GetRelativePath(root, folder);
        return relative == "." ? "" : relative;
    }
}
