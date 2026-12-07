using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Atoll.App.Terminals;
using Atoll.Core.Terminal;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Name completion in the terminal: while typing, a popup above the cursor offers files and folders
/// (folders only after cd) and, in git commands, branches, remotes and tags.
/// ↑↓ choose, Tab/Enter insert, Esc closes, Ctrl+Space opens it for an empty word.
/// Choosing a folder opens its contents right away, so a path is picked level by level.
/// </summary>
public partial class MainWindow
{
    private readonly ObservableCollection<CompletionRow> _completionRows = new();
    /// <summary>Branch / remote / tag names from the git plugin; null while it is off.</summary>
    private ITerminalGitNames? _terminalGitNames;
    private DispatcherTimer _completionTimer = null!;
    private CancellationTokenSource? _completionCts;
    private CompletionResult _completion = CompletionResult.Empty;
    private string? _completionLine;
    private bool _completionRequested;
    private bool _completionForced;

    private bool IsCompletionOpen => CompletionPopup.IsOpen;

    private void InitTerminalCompletion()
    {
        CompletionList.ItemsSource = _completionRows;
        _completionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
        _completionTimer.Tick += (_, _) =>
        {
            _completionTimer.Stop();
            _ = UpdateCompletionAsync();
        };

        // Typed characters: ask for suggestions once the shell has echoed them.
        AddHandler(TextInputEvent, (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Text) && IsTerminalFocused())
            {
                RequestCompletion(force: false);
            }
        }, RoutingStrategies.Tunnel);

        TerminalHost.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!IsTerminalFocused())
            {
                CloseCompletion();
            }
        });
    }

    /// <summary>Connects a new terminal tab: its output may complete the line we are waiting for.</summary>
    private void AttachCompletion(TerminalSession session)
    {
        session.OutputFed += () =>
        {
            if (session == _activeTerminal && (_completionRequested || IsCompletionOpen))
            {
                RestartCompletionTimer();
            }
        };
    }

    private void RequestCompletion(bool force)
    {
        _completionRequested = true;
        _completionForced |= force;
        RestartCompletionTimer();
    }

    private void RestartCompletionTimer()
    {
        _completionTimer.Stop();
        _completionTimer.Start();
    }

    private async Task UpdateCompletionAsync()
    {
        if (_activeTerminal is not { } session || !IsTerminalFocused())
        {
            CloseCompletion();
            return;
        }

        var line = session.GetInputBeforeCursor();
        if (line is null)
        {
            CloseCompletion();
            return;
        }

        if (line == _completionLine && !_completionRequested)
        {
            return; // output that did not change the typed line (e.g. a cursor blink)
        }

        var force = _completionForced;
        _completionRequested = false;
        _completionForced = false;
        _completionLine = line;

        _completionCts?.Cancel();
        var cts = _completionCts = new CancellationTokenSource();
        var cwd = session.CurrentDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        CompletionResult result;
        try
        {
            result = await Task.Run(() => TerminalCompletion.CompleteAsync(
                line, cwd, session.Profile.Kind, force, ct => _terminalGitNames?.GetAsync(cwd, ct) ?? Task.FromResult(GitNames.None), cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("terminal.completionError", "Terminal completion: {0}", ex.Message);
            return;
        }

        if (cts.IsCancellationRequested || session != _activeTerminal || session.GetInputBeforeCursor() != line)
        {
            return; // the user typed on while we were looking
        }

        // Nothing to add: the word is already exactly the only suggestion.
        if (result.Items.Count == 0 || (result.Items.Count == 1 && result.Items[0].InsertText == LastRawWord(line, result)))
        {
            CloseCompletion();
            return;
        }

        ShowCompletion(session, result);
    }

    private static string LastRawWord(string line, CompletionResult result) =>
        line[Math.Max(0, line.Length - result.ReplaceLength)..];

    private void ShowCompletion(TerminalSession session, CompletionResult result)
    {
        _completion = result;
        _completionRows.Clear();
        foreach (var item in result.Items)
        {
            _completionRows.Add(new CompletionRow(item));
        }

        CompletionList.SelectedIndex = 0;
        CompletionList.ScrollIntoView(0);

        // Above the word being typed, like in JetBrains IDEs; Avalonia flips it below if there is no room.
        // The caret cell from the model; cell size from the control's size and the grid of the terminal.
        var model = session.Model;
        var cols = Math.Max(1, model.Terminal.Cols);
        var rows = Math.Max(1, model.Terminal.Rows);
        var cellWidth = session.View.Bounds.Width / cols;
        var cellHeight = session.View.Bounds.Height / rows;
        var caretX = model.CaretColumn * cellWidth;
        var caretY = model.CaretRow * cellHeight;
        var wordWidth = Math.Min(caretX, result.ReplaceLength * cellWidth);
        CompletionPopup.PlacementTarget = session.View;
        CompletionPopup.PlacementRect = new Rect(Math.Max(0, caretX - wordWidth - 8), caretY, Math.Max(1, wordWidth), cellHeight);
        CompletionPopup.Placement = PlacementMode.AnchorAndGravity;
        CompletionPopup.PlacementAnchor = PopupAnchor.TopLeft;
        CompletionPopup.PlacementGravity = PopupGravity.TopRight;
        CompletionPopup.IsOpen = true;
    }

    private void CloseCompletion()
    {
        _completionCts?.Cancel();
        _completionTimer?.Stop();
        _completionRequested = false;
        _completionForced = false;
        _completionLine = null;
        if (CompletionPopup.IsOpen)
        {
            CompletionPopup.IsOpen = false;
        }
    }

    /// <summary>Replaces the typed word with the suggestion: backspaces over it, then types the new text.</summary>
    private void AcceptCompletion(CompletionRow row)
    {
        if (_activeTerminal is not { } session)
        {
            return;
        }

        var erase = new string('\x7f', _completion.ReplaceLength);
        session.SendText(erase + row.Item.InsertText);
        CloseCompletion();

        if (row.Item.IsFolder)
        {
            // Show what is inside right away: the next level of the path.
            RequestCompletion(force: true);
        }
    }

    private void OnCompletionItemTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CompletionRow row)
        {
            AcceptCompletion(row);
            _activeTerminal?.View.Focus();
        }
    }

    /// <summary>Keys for the popup and for asking for it. Returns true when the key was used.</summary>
    private bool HandleCompletionKey(KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control)
        {
            RequestCompletion(force: true);
            return true;
        }

        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            if (IsCompletionOpen && CompletionList.SelectedItem is CompletionRow selected
                && _completionLine is { } line && selected.Item.InsertText != LastRawWord(line, _completion))
            {
                AcceptCompletion(selected);
                return true;
            }

            // The command runs: no suggestions until the next prompt.
            CloseCompletion();
            _activeTerminal?.MarkCommandSubmitted();
            _terminalGitNames?.Invalidate(); // the command may create or delete branches
            return false;
        }

        if (e.Key is Key.Back or Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            if (IsCompletionOpen)
            {
                RequestCompletion(force: false);
            }

            return false;
        }

        if (!IsCompletionOpen)
        {
            return false;
        }

        switch (e.Key)
        {
            case Key.Up:
                MoveCompletionSelection(-1);
                return true;
            case Key.Down:
                MoveCompletionSelection(+1);
                return true;
            case Key.PageUp:
                MoveCompletionSelection(-8);
                return true;
            case Key.PageDown:
                MoveCompletionSelection(+8);
                return true;
            case Key.Tab when e.KeyModifiers == KeyModifiers.None:
                if (CompletionList.SelectedItem is CompletionRow row)
                {
                    AcceptCompletion(row);
                }

                return true;
            case Key.Escape:
                CloseCompletion();
                return true;
            case Key.Left or Key.Right or Key.Home or Key.End:
                CloseCompletion(); // the cursor leaves the word
                return false;
        }

        return false;
    }

    private void MoveCompletionSelection(int delta)
    {
        if (_completionRows.Count == 0)
        {
            return;
        }

        var index = Math.Clamp(CompletionList.SelectedIndex + delta, 0, _completionRows.Count - 1);
        CompletionList.SelectedIndex = index;
        CompletionList.ScrollIntoView(index);
    }
}
