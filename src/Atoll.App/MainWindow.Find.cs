using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Rendering;
using Atoll.App.Editor;
using Atoll.App.Theme;
using Atoll.Core.Search;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Find and replace in the current file: our own bar in the top right corner of the editor
/// (Ctrl+F, Ctrl+H), using the same search engine as the project search.
/// </summary>
public partial class MainWindow
{
    private const int MaxFileMatches = 20_000;

    private DispatcherTimer _findDebounce = null!;
    private Regex? _findRegex;
    private SearchOptions? _findOptions;
    private bool _findTruncated;
    private bool _moveToNearestOnFind;

    private void InitFind()
    {
        _findDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _findDebounce.Tick += (_, _) =>
        {
            _findDebounce.Stop();
            RecomputeMatches(_moveToNearestOnFind);
            _moveToNearestOnFind = false;
        };

        FindInput.TextChanged += (_, _) => ScheduleFind(moveToNearest: true);
        FindCase.IsCheckedChanged += (_, _) => ScheduleFind(moveToNearest: true);
        FindWord.IsCheckedChanged += (_, _) => ScheduleFind(moveToNearest: true);
        FindRegex.IsCheckedChanged += (_, _) => ScheduleFind(moveToNearest: true);

        FindInput.AddHandler(KeyDownEvent, OnFindInputKeyDown, RoutingStrategies.Tunnel);
        ReplaceInput.AddHandler(KeyDownEvent, OnReplaceInputKeyDown, RoutingStrategies.Tunnel);

        // Tunnel on the window: catch Ctrl+F / Ctrl+H before the editor opens its own search panel.
        AddHandler(KeyDownEvent, OnWindowKeyDownForFind, RoutingStrategies.Tunnel);
    }

    private void ApplyFindBrushes(DerivedPalette p)
    {
        _findRenderer.MatchBrush = new SolidColorBrush(Color.FromArgb(0x40, p.Accent.R, p.Accent.G, p.Accent.B));
        _findRenderer.CurrentBrush = new SolidColorBrush(Color.FromArgb(0x99, p.Accent.R, p.Accent.G, p.Accent.B));
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    // ---------- Keys ----------

    private void OnWindowKeyDownForFind(object? sender, KeyEventArgs e)
    {
        // Ctrl+F, Ctrl+H and Esc mean something else to a shell.
        if (PaletteLayer.IsVisible || IsTerminalFocused())
        {
            return;
        }

        if (e.Key == Key.F3 && _active is { HasEditor: true })
        {
            if (!FindBar.IsVisible)
            {
                OpenFind(replace: false);
            }
            else
            {
                FindNext(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : +1);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && FindBar.IsVisible)
        {
            CloseFind();
            e.Handled = true;
        }
    }

    private void OnFindInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            FlushPendingFind();
            FindNext(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : +1);
            e.Handled = true;
        }
    }

    private void OnReplaceInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            FlushPendingFind();
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                ReplaceAllInFile();
            }
            else
            {
                ReplaceCurrent();
            }
            e.Handled = true;
        }
    }

    // ---------- Buttons ----------

    private void OnFindPrevClick(object? sender, RoutedEventArgs e) { FlushPendingFind(); FindNext(-1); }
    private void OnFindNextClick(object? sender, RoutedEventArgs e) { FlushPendingFind(); FindNext(+1); }
    private void OnFindCloseClick(object? sender, RoutedEventArgs e) => CloseFind();
    private void OnFindReplaceToggleClick(object? sender, RoutedEventArgs e) => SetReplaceMode(!ReplaceRow.IsVisible);
    private void OnReplaceOneClick(object? sender, RoutedEventArgs e) { FlushPendingFind(); ReplaceCurrent(); }
    private void OnReplaceAllInFileClick(object? sender, RoutedEventArgs e) { FlushPendingFind(); ReplaceAllInFile(); }

    // ---------- Open / close ----------

    private void OpenFind(bool replace)
    {
        if (_active is not { HasEditor: true })
        {
            return;
        }

        FindBar.IsVisible = true;
        SetReplaceMode(replace);

        if (Editor.SelectedText is { Length: > 0 and < 200 } selected && !selected.Contains('\n'))
        {
            FindInput.Text = selected;
        }

        if (replace && !string.IsNullOrEmpty(FindInput.Text))
        {
            ReplaceInput.Focus();
            ReplaceInput.SelectAll();
        }
        else
        {
            FindInput.Focus();
            FindInput.SelectAll();
        }

        RecomputeMatches(moveToNearest: false);
    }

    private void CloseFind()
    {
        FindBar.IsVisible = false;
        _findDebounce.Stop();
        _findRenderer.Matches.Clear();
        _findRenderer.Current = -1;
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        if (_active is { HasEditor: true })
        {
            Editor.Focus();
        }
    }

    private void SetReplaceMode(bool replace)
    {
        ReplaceRow.IsVisible = replace;
        FindChevron.RenderTransform = new RotateTransform(replace ? 0 : -90);
    }

    // ---------- Matching ----------

    private void ScheduleFind(bool moveToNearest)
    {
        _moveToNearestOnFind |= moveToNearest;
        _findDebounce.Stop();
        _findDebounce.Start();
    }

    /// <summary>Runs a pending search right away (e.g. Enter pressed right after typing).</summary>
    private void FlushPendingFind()
    {
        if (_findDebounce.IsEnabled)
        {
            _findDebounce.Stop();
            RecomputeMatches(_moveToNearestOnFind);
            _moveToNearestOnFind = false;
        }
    }

    /// <summary>
    /// Finds all matches in the current document. With moveToNearest the first match at or after
    /// the selection start becomes current and is selected (search-as-you-type).
    /// </summary>
    private void RecomputeMatches(bool moveToNearest)
    {
        var matches = _findRenderer.Matches;
        matches.Clear();
        _findRenderer.Current = -1;
        _findRegex = null;
        _findTruncated = false;

        var query = FindInput.Text ?? "";
        if (!FindBar.IsVisible || _active is not { HasEditor: true } || query.Length == 0)
        {
            FindCount.Text = "";
            Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
            return;
        }

        _findOptions = new SearchOptions(query,
            MatchCase: FindCase.IsChecked == true,
            WholeWord: FindWord.IsChecked == true,
            UseRegex: FindRegex.IsChecked == true);

        try
        {
            _findRegex = TextSearch.BuildRegex(_findOptions);
            foreach (Match match in _findRegex.Matches(Editor.Document.Text))
            {
                if (match.Length == 0) continue;
                matches.Add((match.Index, match.Length));
                if (matches.Count >= MaxFileMatches)
                {
                    _findTruncated = true;
                    break;
                }
            }
        }
        catch (ArgumentException)
        {
            _findRegex = null;
            FindCount.Text = L.T("find.error", "Error");
            Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
            return;
        }
        catch (RegexMatchTimeoutException)
        {
            matches.Clear();
            FindCount.Text = L.T("find.tooComplex", "Too complex");
            Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
            return;
        }

        if (moveToNearest && matches.Count > 0)
        {
            var from = Editor.SelectionStart;
            var index = matches.FindIndex(m => m.Offset >= from);
            SelectMatch(index >= 0 ? index : 0);
            return;
        }

        // Keep the current match if the editor selection is exactly on one.
        var selStart = Editor.SelectionStart;
        var selLength = Editor.SelectionLength;
        _findRenderer.Current = matches.FindIndex(m => m.Offset == selStart && m.Length == selLength);
        UpdateFindCount();
    }

    private void FindNext(int direction)
    {
        var matches = _findRenderer.Matches;
        if (matches.Count == 0)
        {
            return;
        }

        int index;
        if (_findRenderer.Current >= 0)
        {
            index = (_findRenderer.Current + direction + matches.Count) % matches.Count;
        }
        else if (direction > 0)
        {
            var caret = Editor.CaretOffset;
            index = matches.FindIndex(m => m.Offset >= caret);
            if (index < 0) index = 0;
        }
        else
        {
            var start = Editor.SelectionStart;
            index = matches.FindLastIndex(m => m.Offset < start);
            if (index < 0) index = matches.Count - 1;
        }

        SelectMatch(index);
    }

    private void SelectMatch(int index)
    {
        var (offset, length) = _findRenderer.Matches[index];
        _findRenderer.Current = index;
        Editor.Select(offset, length);
        var location = Editor.Document.GetLocation(offset);
        Editor.ScrollTo(location.Line, location.Column);
        UpdateFindCount();
    }

    private void UpdateFindCount()
    {
        var count = _findRenderer.Matches.Count;
        FindCount.Text = count == 0
            ? L.T("find.noMatches", "No matches")
            : L.T("find.position", "{0} of {1:N0}{2}", (_findRenderer.Current >= 0 ? _findRenderer.Current + 1 : 0), count, (_findTruncated ? "+" : ""));
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    // ---------- Replace ----------

    /// <summary>Replaces the current match (if it is selected) and moves to the next one.</summary>
    private void ReplaceCurrent()
    {
        if (_findRegex is null || _findOptions is null || _findRenderer.Current < 0)
        {
            FindNext(+1);
            return;
        }

        var (offset, length) = _findRenderer.Matches[_findRenderer.Current];
        if (Editor.SelectionStart != offset || Editor.SelectionLength != length)
        {
            FindNext(+1);
            return;
        }

        var document = Editor.Document;
        var match = _findRegex.Match(document.Text, offset);
        if (!match.Success || match.Index != offset)
        {
            FindNext(+1);
            return;
        }

        var replacement = ReplacementFor(match);
        document.Replace(offset, length, replacement);

        // Recompute right away and continue after the inserted text.
        _findDebounce.Stop();
        RecomputeMatches(moveToNearest: false);
        var next = _findRenderer.Matches.FindIndex(m => m.Offset >= offset + replacement.Length);
        if (_findRenderer.Matches.Count > 0)
        {
            SelectMatch(next >= 0 ? next : 0);
        }
    }

    /// <summary>Replaces every match in the file as one Ctrl+Z step, keeping the caret where it was.</summary>
    private void ReplaceAllInFile()
    {
        if (_findRegex is null || _findOptions is null)
        {
            return;
        }

        var document = Editor.Document;
        var matches = _findRegex.Matches(document.Text).Where(m => m.Length > 0).ToList();
        if (matches.Count == 0)
        {
            return;
        }

        using (document.RunUpdate())
        {
            // From the end, so earlier offsets stay valid.
            for (var i = matches.Count - 1; i >= 0; i--)
            {
                document.Replace(matches[i].Index, matches[i].Length, ReplacementFor(matches[i]));
            }
        }

        _findDebounce.Stop();
        RecomputeMatches(moveToNearest: false);
        FindCount.Text = L.T("find.replaced", "Replaced: {0:N0}", matches.Count);
    }

    private string ReplacementFor(Match match)
    {
        var replacement = ReplaceInput.Text ?? "";
        return _findOptions is { UseRegex: true } ? match.Result(replacement) : replacement;
    }
}
