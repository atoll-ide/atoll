using System;
using System.Linq;
using Avalonia.Threading;
using Atoll.App.Editor;
using Atoll.App.UI;
using Atoll.Core.Localization;
using Atoll.Sdk;
using Atoll.Sdk.UI;

namespace Atoll.App;

/// <summary>
/// The Problems panel (a side panel like the plugins' ones): the errors and warnings of the open files. It is
/// rebuilt 200 ms after the last change of any file's diagnostics, and only once it has been opened.
/// Ctrl+Shift+M opens it.
/// </summary>
public partial class MainWindow
{
    private ProblemsPanel? _problemsPanel;
    private ISidePanel? _problemsSlot;
    private DispatcherTimer? _problemsTimer;

    private void InitProblems()
    {
        _problemsSlot = ((IIdeHost)this).AddSidePanel(new SidePanelOptions
        {
            Id = "problems",
            Title = L.T("panels.problems", "Problems"),
            ToolTip = "Ctrl+Shift+M",
            Icon = Icons.Problems,
            CreateContent = () => _problemsPanel = new ProblemsPanel(OpenProblem),
            Shown = RefreshProblems,
        });

        _editorService.DocumentOpened += document =>
        {
            if (document is EditorDocument editor)
            {
                editor.DiagnosticsChanged += ScheduleProblems;
            }

            ScheduleProblems();
        };
        _editorService.DocumentClosed += _ => ScheduleProblems();
        TerminalToggleButton.Content = IconView.Create(Icons.Terminal, 14);
        Command("view.problems", L.T("command.view.problems", "Show Problems"), "Ctrl+Shift+M", () => _problemsSlot?.Show());
    }

    private void ScheduleProblems()
    {
        if (_problemsPanel is null)
        {
            return; // never opened: nothing to keep up to date
        }

        _problemsTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) =>
        {
            _problemsTimer!.Stop();
            RefreshProblems();
        });
        _problemsTimer.Stop();
        _problemsTimer.Start();
    }

    private void RefreshProblems()
    {
        if (_problemsPanel is null)
        {
            return;
        }

        var problems = _editorService.OpenDocuments.OfType<EditorDocument>()
            .SelectMany(document => document.Diagnostics.Select(d =>
            {
                var (line, column) = document.LocationOf(d.StartOffset);
                return new Problem(document.FilePath, line, column, d.Severity, d.Message, d.Code, d.Source);
            }))
            .ToList();
        _problemsPanel.Show(problems, _tree.RootPath);
    }

    private void OnDiagnosticsTextPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e) => _problemsSlot?.Show();

    private void OnTerminalToggleClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ToggleTerminal();

    private void OpenProblem(Problem problem) =>
        _ = ((IIdeHost)this).OpenFileAtAsync(problem.Path, problem.Line - 1, problem.Column - 1);
}
