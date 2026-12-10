using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AgentsPlugin.Review;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Localization;

namespace AgentsPlugin.Chat;

/// <summary>
/// The files a turn changed: a card after the answer with each file (its diff on a click, undo per file) and
/// "Оставить" / "Откатить всё". Undo asks first about files that changed again after the turn.
/// </summary>
internal sealed class ChangesView : ItemView
{
    /// <summary>A curved arrow back: undo.</summary>
    private const string UndoIcon = "M 9 13.5 L 4.5 9 L 9 4.5 M 4.5 9 L 14.5 9 A 5.5 5.5 0 0 1 14.5 20 L 10.5 20";

    private readonly TurnChanges _changes;
    private readonly ChatController _chat;
    private readonly IIdeHost _host;
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _added = new() { Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _removed = new() { Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _verdict = new() { Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _rows = new() { Spacing = 1 };
    private readonly WrapPanel _buttons = new();
    private bool _busy;

    public ChangesView(TurnChanges changes, ChatController chat, IIdeHost host)
    {
        _changes = changes;
        _chat = chat;
        _host = host;
        Ui.Bind(_added, TextBlock.ForegroundProperty, "Ide.Accent");
        Ui.Bind(_removed, TextBlock.ForegroundProperty, "Ide.Error");

        var header = new DockPanel();
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        left.Children.Add(Ui.Icon(Icons.Edit, 14, "Ide.Accent"));
        left.Children.Add(_title);
        left.Children.Add(_added);
        left.Children.Add(_removed);
        DockPanel.SetDock(_verdict, Dock.Right);
        header.Children.Add(_verdict);
        header.Children.Add(left);

        var keep = new Button { Classes = { "primary" }, Content = L.T("agents.changes.keep", "Keep"), MinWidth = 96, Margin = new Thickness(0, 0, 6, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(keep, L.T("agents.changes.keep.tip", "Accept the agent's edits (they can be undone later with Git)"));
        keep.Click += (_, _) => _chat.Keep(_changes);
        var revertAll = new Button { Content = L.T("agents.changes.revertAll", "Revert All"), MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(revertAll, L.T("agents.changes.revertAll.tip", "Bring the files back to what they were before this turn of the agent"));
        revertAll.Click += (_, _) => _ = RevertAsync(_changes.Files.Where(f => f.State == ChangeState.Open && f.CanRevert).ToList());
        _buttons.Children.Add(keep);
        _buttons.Children.Add(revertAll);

        var card = new StackPanel { Spacing = 6 };
        card.Children.Add(header);
        card.Children.Add(new ScrollViewer { MaxHeight = 260, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _rows });
        card.Children.Add(_buttons);
        Control = new Border { Classes = { "banner" }, Margin = new Thickness(0, 4, 0, 4), Child = card };
        Update();
    }

    public override Control Control { get; }

    public override void Update()
    {
        var files = _changes.Files;
        _title.Text = L.Plural("agents.changes.title", files.Count, "Changed: {0} file", "Changed: {0} files");
        _added.Text = $"+{_changes.LinesAdded}";
        _removed.Text = $"−{_changes.LinesRemoved}";
        var open = files.Count(f => f.State == ChangeState.Open);
        var reverted = files.Count(f => f.State == ChangeState.Reverted);
        _verdict.Text = open > 0 ? "" : reverted == files.Count ? L.T("agents.changes.reverted", "reverted") : reverted > 0 ? L.T("agents.changes.revertedSome", "reverted {0} of {1}", reverted, files.Count) : L.T("agents.changes.kept", "kept");
        _buttons.IsVisible = open > 0 && !_busy;

        _rows.Children.Clear();
        foreach (var file in files)
        {
            _rows.Children.Add(Row(file));
        }
    }

    private Control Row(FileChange file)
    {
        var row = new DockPanel();
        var mark = new TextBlock
        {
            Text = file.Kind switch { ChangeKind.Added => "A", ChangeKind.Deleted => "D", _ => "M" },
            Width = 14,
            FontFamily = Ui.CodeFont,
            VerticalAlignment = VerticalAlignment.Center,
        }.WithFontSize(UiFont.Medium);
        Ui.Bind(mark, TextBlock.ForegroundProperty, file.Kind == ChangeKind.Deleted ? "Ide.Error" : "Ide.Accent");
        ToolTip.SetTip(mark, file.Kind switch { ChangeKind.Added => L.T("agents.changes.added", "New file"), ChangeKind.Deleted => L.T("agents.changes.deleted", "Deleted"), _ => L.T("agents.changes.modified", "Modified") });
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);

        if (file.State == ChangeState.Open && !_busy)
        {
            if (file.CanRevert)
            {
                var undo = new Button { Classes = { "flat" }, Content = Ui.Icon(UndoIcon, 13), Padding = new Thickness(5, 3), VerticalAlignment = VerticalAlignment.Center };
                ToolTip.SetTip(undo, file.Kind == ChangeKind.Added ? L.T("agents.changes.undoNew", "Revert: delete this new file") : L.T("agents.changes.undo", "Revert the file to what it was before the turn"));
                Avalonia.Automation.AutomationProperties.SetName(undo, L.T("agents.changes.undo.name", "Revert") + file.Path);
                undo.Click += (_, _) => _ = RevertAsync([file]);
                DockPanel.SetDock(undo, Dock.Right);
                row.Children.Add(undo);
            }
            else
            {
                var note = new TextBlock { Classes = { "caption" }, Text = L.T("agents.changes.noCopy", "no copy"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
                ToolTip.SetTip(note, L.T("agents.changes.noCopy.tip", "The old content was not saved (a large or binary file) — it cannot be reverted"));
                DockPanel.SetDock(note, Dock.Right);
                row.Children.Add(note);
            }
        }
        else if (file.State == ChangeState.Reverted)
        {
            var note = new TextBlock { Classes = { "caption" }, Text = L.T("agents.changes.revertedOne", "reverted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
            DockPanel.SetDock(note, Dock.Right);
            row.Children.Add(note);
        }

        var exists = file.State == ChangeState.Reverted ? file.Kind != ChangeKind.Added : file.Kind != ChangeKind.Deleted;
        if (exists)
        {
            var go = new Button { Classes = { "flat" }, Content = Ui.Icon(Icons.File, 13), Padding = new Thickness(5, 3), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(go, file.State == ChangeState.Reverted ? L.T("agents.changes.open", "Open the file") : L.T("agents.changes.openAtChange", "Open the file at the first changed line"));
            Avalonia.Automation.AutomationProperties.SetName(go, L.T("agents.changes.open.name", "Open") + file.Path);
            go.Click += (_, _) => _ = _chat.OpenChangedFileAsync(_changes, file);
            DockPanel.SetDock(go, Dock.Right);
            row.Children.Add(go);
        }

        if (file.LinesAdded is { } added && file.LinesRemoved is { } removed && file.State != ChangeState.Reverted)
        {
            var counts = new TextBlock { Classes = { "caption" }, Text = $"+{added} −{removed}", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
            DockPanel.SetDock(counts, Dock.Right);
            row.Children.Add(counts);
        }

        var name = new TextBlock
        {
            Text = file.Path.Replace('\\', '/'),
            FontFamily = Ui.CodeFont,
            TextTrimming = TextTrimming.LeadingCharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = file.State == ChangeState.Reverted ? 0.55 : 1,
            TextDecorations = file.State == ChangeState.Reverted ? TextDecorations.Strikethrough : null,
        }.WithFontSize(UiFont.Medium);
        var open = new Button
        {
            Classes = { "flat" },
            Padding = new Thickness(4, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = name,
        };
        ToolTip.SetTip(open, L.T("agents.changes.diff", "Show the difference"));
        open.Click += (_, _) => _ = _chat.OpenDiffAsync(_changes, file);
        row.Children.Add(open);
        return row;
    }

    private async Task RevertAsync(IReadOnlyList<FileChange> files)
    {
        if (_busy || files.Count == 0)
        {
            return;
        }

        _busy = true;
        Update();
        try
        {
            var changedSince = await _chat.RevertAsync(_changes, files, force: false);
            if (changedSince.Count > 0)
            {
                var names = string.Join(", ", changedSince.Take(3).Select(f => System.IO.Path.GetFileName(f.Path))) + (changedSince.Count > 3 ? "…" : "");
                var answer = await _host.ShowBannerAsync("agents-revert",
                    L.Plural("agents.changes.changedSince", changedSince.Count, "After the agent's turn the file changed again ({1}). Revert anyway? Those changes will be lost.", "After the agent's turn the files changed again ({1}). Revert anyway? Those changes will be lost.", names),
                    [L.T("agents.changes.revert", "Revert"), L.T("agents.changes.leave", "Leave Alone")]);
                if (answer == 0)
                {
                    await _chat.RevertAsync(_changes, changedSince, force: true);
                }
            }
        }
        finally
        {
            _busy = false;
            Update();
        }
    }
}
