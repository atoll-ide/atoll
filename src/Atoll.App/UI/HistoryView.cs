using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Atoll.Core.Editing;
using Atoll.Core.Files;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>What the history of a file asks the window for.</summary>
/// <param name="Current">The text a version is compared with: the editor's, else the disk's.</param>
public sealed record HistoryViewHost(FileHistory History, Func<string> Current, Action<FileVersion> Restore, Action<FileVersion, string> OpenDiff);

/// <summary>
/// The versions of one file by day; the chosen one shows what would change if it came back, as a difference from the
/// current text.
/// </summary>
public sealed class HistoryView : UserControl
{
    /// <summary>More lines of a difference are for an editor tab.</summary>
    private const int MaxLines = 300;

    private readonly string _path;
    private readonly HistoryViewHost _host;
    private readonly ListDetailsView _view;
    private Dictionary<string, FileVersion> _versions = new(StringComparer.Ordinal);

    public HistoryView(string path, HistoryViewHost host)
    {
        _path = path;
        _host = host;
        _view = new ListDetailsView(DetailsOf, L.T("history.filter", "Find a version"), L.T("history.back", "All Versions"));
        _view.SearchChanged += Refresh;
        _view.Header.Margin = HistoryRows.HeaderMargin;
        _view.Header.Children.Add(HistoryRows.Title(Path.GetFileName(path)));
        _view.Header.Children.Add(Details.Caption(path));
        Content = _view;
        HistoryRows.FollowChanges(this, host.History, changed => changed is null || changed.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase), Refresh);
    }

    private void Refresh()
    {
        var versions = _host.History.Versions(_path);
        // By time and content, not by place: the list grows at the top while it is open.
        _versions = versions.GroupBy(v => $"{v.TimeUtc.Ticks}:{v.Hash}").ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var rows = _versions.Select(v => (v.Value.TimeUtc, Row: new ListRow(v.Key, HistoryRows.Icon(v.Value.Kind),
                v.Value.TimeUtc.ToLocalTime().ToString("HH:mm:ss", L.Culture), HistoryRows.Reason(v.Value.Kind))))
            .Where(r => HistoryRows.Matches(_view.SearchText, r.Row.Name, r.Row.Summary));
        _view.Show(HistoryRows.ByDay(rows), versions.Count > 0
            ? L.T("history.nothingFound", "Nothing found")
            : !_host.History.Accepts(_path)
                ? L.T("history.notKept", "No versions of this file are kept: it can hold passwords or keys, or it belongs to a tool")
                : L.T("history.empty", "No versions yet. They appear when the file is opened and saved in Atoll"), _versions.ContainsKey);
    }

    private IEnumerable<Control> DetailsOf(string id)
    {
        if (!_versions.TryGetValue(id, out var version))
        {
            yield break;
        }

        yield return Details.Head(HistoryRows.Icon(version.Kind), version.TimeUtc.ToLocalTime().ToString("f", L.Culture),
            $"{HistoryRows.Reason(version.Kind)} · {HistoryRows.Size(version.Size)}");
        var restore = new Button { Content = L.T("history.restore", "Bring This Version Back"), Classes = { "primary", "small" }, Tag = "restore", IsEnabled = false };
        ToolTip.SetTip(restore, L.T("history.restore.tip", "The current text goes to the history first, so this can be undone"));
        restore.Click += (_, _) => _host.Restore(version);
        var open = new Button { Content = L.T("history.openDiff", "Open the Difference in a Tab"), Classes = { "small" }, Tag = "diff", IsEnabled = false };
        yield return Details.Buttons(restore, open);

        var place = new StackPanel { Spacing = 8 };
        yield return place;
        _ = ShowDifferenceAsync(version, place, restore, open);
    }

    private async Task ShowDifferenceAsync(FileVersion version, StackPanel place, Button restore, Button open)
    {
        var current = _host.Current();
        var name = Path.GetFileName(_path);
        var (readable, same, diff) = await Task.Run(() =>
        {
            if (_host.History.Read(version) is not { } bytes)
            {
                return (false, false, null);
            }

            var text = TextFile.Decode(bytes).Text;
            var lines = text == current ? [] : LineDiff.Compare(LineDiff.SplitLines(current), LineDiff.SplitLines(text));
            return (true, text == current, lines is null ? null : LineDiff.Unified(lines, name, name));
        });

        restore.IsEnabled = readable && !same;
        if (!readable)
        {
            place.Children.Add(Details.Caption(L.T("history.unreadable", "This version cannot be read any more: its file is damaged or gone.")));
        }
        else if (same)
        {
            place.Children.Add(Details.Caption(L.T("history.same", "The file has this text now.")));
        }
        else if (diff is null)
        {
            place.Children.Add(Details.Caption(L.T("history.tooDifferent", "Too much has changed to show it line by line.")));
        }
        else if (diff.Length == 0)
        {
            place.Children.Add(Details.Caption(L.T("history.onlyEndings", "The lines are the same: only line endings differ.")));
        }
        else
        {
            open.IsEnabled = true;
            open.Click += (_, _) => _host.OpenDiff(version, diff);
            var lines = diff.TrimEnd('\n').Split('\n').Skip(2).ToList(); // without the two lines with the file's name
            place.Children.Add(Details.Caption(L.T("history.legend", "If you bring it back: green lines appear, red ones go.")));
            place.Children.Add(MarkdownView.CodeBlock(string.Join('\n', lines.Take(MaxLines)), "diff", this));
            if (lines.Count > MaxLines)
            {
                place.Children.Add(Details.Caption(L.Plural("history.moreLines", lines.Count - MaxLines, "{0} more line: open the difference in a tab", "{0} more lines: open the difference in a tab")));
            }
        }
    }
}

/// <summary>Files of the open folder that are gone from the disk and can be brought back.</summary>
public sealed class DeletedFilesView : UserControl
{
    private const int PreviewLines = 200;

    private readonly string _root;
    private readonly FileHistory _history;
    private readonly Action<DeletedFile> _restore;
    private readonly Action<DeletedFile> _showHistory;
    private readonly ListDetailsView _view;
    private Dictionary<string, DeletedFile> _files = new(StringComparer.OrdinalIgnoreCase);

    public DeletedFilesView(string root, FileHistory history, Action<DeletedFile> restore, Action<DeletedFile> showHistory)
    {
        _root = root;
        _history = history;
        _restore = restore;
        _showHistory = showHistory;
        _view = new ListDetailsView(DetailsOf, L.T("history.deleted.filter", "Find a file"), L.T("history.deleted.back", "All Files"));
        _view.SearchChanged += Refresh;
        _view.Header.Margin = HistoryRows.HeaderMargin;
        _view.Header.Children.Add(HistoryRows.Title(L.T("history.deleted.tab", "Deleted Files")));
        _view.Header.Children.Add(Details.Caption(L.T("history.deleted.intro", "Files of this folder that were opened in Atoll and are not on the disk any more. The day is when the text last changed.")));
        Content = _view;
        HistoryRows.FollowChanges(this, history, _ => true, Refresh);
    }

    /// <summary>Also called when files of the folder appeared or went.</summary>
    public void Refresh()
    {
        _files = _history.Deleted(_root).ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var rows = _files.Values.Select(f => (f.Last.TimeUtc, Row: new ListRow(f.Path, Icons.File, Path.GetFileName(f.Path), Path.GetRelativePath(_root, f.Path))))
            .Where(r => HistoryRows.Matches(_view.SearchText, r.Row.Summary));
        _view.Show(HistoryRows.ByDay(rows), _files.Count > 0
            ? L.T("history.nothingFound", "Nothing found")
            : L.T("history.deleted.none", "No deleted files. Only files that were opened in Atoll can be brought back"), _files.ContainsKey);
    }

    private IEnumerable<Control> DetailsOf(string path)
    {
        if (!_files.TryGetValue(path, out var file))
        {
            yield break;
        }

        yield return Details.Head(Icons.File, Path.GetFileName(path), $"{Path.GetRelativePath(_root, path)} · {file.Last.TimeUtc.ToLocalTime().ToString("g", L.Culture)} · {HistoryRows.Size(file.Last.Size)}");
        var restore = new Button { Content = L.T("history.deleted.restore", "Bring the File Back"), Classes = { "primary", "small" }, Tag = "restore" };
        restore.Click += (_, _) => _restore(file);
        var history = new Button { Content = L.T("command.file.history", "File History"), Classes = { "small" }, Tag = "history" };
        history.Click += (_, _) => _showHistory(file);
        yield return Details.Buttons(restore, history);

        var place = new StackPanel();
        yield return place;
        _ = ShowTextAsync(file, place, restore);
    }

    private async Task ShowTextAsync(DeletedFile file, StackPanel place, Button restore)
    {
        var text = await Task.Run(() => _history.Read(file.Last) is { } bytes ? string.Join('\n', LineDiff.SplitLines(TextFile.Decode(bytes).Text).Take(PreviewLines)) : null);
        restore.IsEnabled = text is not null;
        place.Children.Add(text is null
            ? Details.Caption(L.T("history.unreadable", "This version cannot be read any more: its file is damaged or gone."))
            : MarkdownView.CodeBlock(text, Path.GetExtension(file.Path).TrimStart('.'), this));
    }
}

/// <summary>What both lists have in common.</summary>
internal static class HistoryRows
{
    /// <summary>The title in line with the list below; pages of the settings bring this space with their own title.</summary>
    public static readonly Thickness HeaderMargin = new(SettingsParts.Side, 20, SettingsParts.Side, 14);

    public static TextBlock Title(string text) =>
        new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }.WithFontSize(UiFont.Title);

    public static string Reason(VersionKind kind) => kind switch
    {
        VersionKind.Opened => L.T("history.kind.opened", "As it was when opened"),
        VersionKind.Saved => L.T("history.kind.saved", "Saved"),
        VersionKind.AutoSaved => L.T("history.kind.autoSaved", "Auto save"),
        VersionKind.Replaced => L.T("history.kind.replaced", "Replace in the project"),
        VersionKind.External => L.T("history.kind.external", "Changed outside Atoll"),
        VersionKind.Restored => L.T("history.kind.restored", "Brought back from the history"),
        _ => L.T("history.kind.unsaved", "Edits that were not saved"),
    };

    public static string Icon(VersionKind kind) => kind switch
    {
        VersionKind.Opened => Icons.File,
        VersionKind.Saved => Icons.Check,
        VersionKind.AutoSaved => Icons.Refresh,
        VersionKind.Replaced => Icons.Search,
        VersionKind.External => Icons.Terminal,
        VersionKind.Restored => Icons.History,
        _ => Icons.Edit,
    };

    public static string Size(long bytes) => bytes < 1 << 20 ? L.T("size.kb", "{0} KB", Math.Max(1, bytes / 1024)) : L.T("size.mb", "{0:N1} MB", bytes / 1024.0 / 1024.0);

    public static bool Matches(string search, params string[] texts) =>
        search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => texts.Any(t => t.Contains(w, StringComparison.CurrentCultureIgnoreCase)));

    /// <summary>The newest day first; the rows keep their order.</summary>
    public static IReadOnlyList<ListRowGroup> ByDay(IEnumerable<(DateTime TimeUtc, ListRow Row)> rows) =>
        rows.GroupBy(r => r.TimeUtc.ToLocalTime().Date)
            .OrderByDescending(g => g.Key)
            .Select(g => new ListRowGroup(g.Key.ToString("yyyy-MM-dd"), Day(g.Key), g.Select(r => r.Row).ToList()))
            .ToList();

    private static string Day(DateTime day)
    {
        var today = DateTime.Today;
        return day == today ? L.T("history.today", "Today")
            : day == today.AddDays(-1) ? L.T("history.yesterday", "Yesterday")
            : day.ToString(day.Year == today.Year ? "M" : "D", L.Culture);
    }

    /// <summary>Refreshes a view when it is shown and while it is, after the history has changed.</summary>
    public static void FollowChanges(Control view, FileHistory history, Func<string?, bool> matters, Action refresh)
    {
        void OnChanged(string? path)
        {
            if (matters(path))
            {
                Dispatcher.UIThread.Post(refresh);
            }
        }

        view.AttachedToVisualTree += (_, _) =>
        {
            history.Changed += OnChanged;
            refresh();
        };
        view.DetachedFromVisualTree += (_, _) => history.Changed -= OnChanged;
    }
}
