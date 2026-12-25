using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Sdk.UI;
using SftpPlugin.Core;
using Atoll.Core.Localization;

namespace SftpPlugin.Views;

/// <summary>
/// The "Синхронизация" tab: servers of the open folder, compare / send / fetch (always through a
/// preview), the preview itself with conflict choices and confirmed deletions, progress and cancel.
/// </summary>
public sealed class SyncPanel : UserControl
{
    private readonly SyncPluginEntry _plugin;
    private readonly Button _profileButton;
    private readonly TextBlock _profileName;
    private readonly TextBlock _message;
    private readonly ProgressBar _progress;
    private readonly Button _cancel;
    private readonly ListBox _list;
    private readonly ObservableCollection<PreviewRow> _rows = new();
    private readonly CheckBox _allowDeletes;
    private readonly Button _run;
    private readonly StackPanel _runArea;
    private readonly WrapPanel _actions;
    private readonly Button _addFirst;

    private SyncProfile? _profile;
    private SyncPreview? _preview;
    private CancellationTokenSource? _work;

    public SyncPanel(SyncPluginEntry plugin)
    {
        _plugin = plugin;

        _profileName = new TextBlock { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _profileButton = new Button
        {
            Classes = { "flat" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(6, 4),
            Content = _profileName,
        };
        ToolTip.SetTip(_profileButton, L.T("sftp.panel.profile.tip", "Server: choose, add"));
        _profileButton.Click += (_, _) => OpenProfileMenu();

        var edit = IconButton(Icons.Settings, L.T("sftp.panel.settings", "Server settings"), () => _ = EditProfileAsync(_profile));
        var header = new DockPanel();
        DockPanel.SetDock(edit, Dock.Right);
        header.Children.Add(edit);
        header.Children.Add(_profileButton);

        _actions = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        _actions.Children.Add(Flat(Icons.Compare, L.T("sftp.panel.compare", "Compare"), L.T("sftp.panel.compare.tip", "What changed on your side and on the server — both ways. Nothing changes until you click “Run”"), () => _ = CompareAsync(SyncDirection.Both)));
        _actions.Children.Add(Flat(Icons.Push, L.T("sftp.panel.upload", "Upload"), L.T("sftp.panel.upload.tip", "Only your changes — to the server (with a preview)"), () => _ = CompareAsync(SyncDirection.Upload)));
        _actions.Children.Add(Flat(Icons.Pull, L.T("sftp.panel.download", "Download"), L.T("sftp.panel.download.tip", "Only the changes from the server — to you (with a preview)"), () => _ = CompareAsync(SyncDirection.Download)));

        _addFirst = new Button { Classes = { "primary" }, Content = L.T("sftp.panel.addServer", "Add Server…"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        _addFirst.Click += (_, _) => _ = EditProfileAsync(null);

        _message = new TextBlock { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6) };

        _progress = new ProgressBar { Height = 4, MinHeight = 4, IsVisible = false, Margin = new Thickness(2, 0, 2, 4) };
        _cancel = new Button { Classes = { "flat", "small" }, Content = L.T("sftp.panel.cancel", "Cancel"), IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
        _cancel.Click += (_, _) => _work?.Cancel();

        _list = new ListBox
        {
            Classes = { "tree" },
            ItemsSource = _rows,
            ItemTemplate = new FuncDataTemplate<PreviewRow>((row, _) => row is null ? new Panel() : RowView(row)),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);

        _allowDeletes = new CheckBox { Content = L.T("sftp.panel.allowDeletes", "Delete files"), IsVisible = false };
        ToolTip.SetTip(_allowDeletes, L.T("sftp.panel.allowDeletes.tip", "Without this check box deletions are skipped: the files stay on both sides"));
        _allowDeletes.IsCheckedChanged += (_, _) => UpdateRunButton();
        _run = new Button { Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        _run.Click += (_, _) => _ = RunAsync();
        _runArea = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 2), IsVisible = false };
        _runArea.Children.Add(_allowDeletes);
        _runArea.Children.Add(_run);

        var top = new StackPanel();
        top.Children.Add(header);
        top.Children.Add(_actions);
        top.Children.Add(_addFirst);
        top.Children.Add(_message);
        top.Children.Add(_progress);
        top.Children.Add(_cancel);

        var root = new DockPanel { Margin = new Thickness(4, 0) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_runArea, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(_runArea);
        root.Children.Add(_list);
        Content = root;

        Refresh();
    }

    public bool IsBusy => _work is not null;

    /// <summary>The open folder changed, or a profile was edited.</summary>
    public void Refresh()
    {
        var profiles = _plugin.ProfilesOfFolder();
        if (_profile is null || !profiles.Contains(_profile))
        {
            _profile = profiles.FirstOrDefault();
            ClearPreview();
        }

        var hasFolder = _plugin.Host.RootFolder is not null;
        _profileName.Text = _profile?.Name ?? (hasFolder ? L.T("sftp.panel.noServer", "No server set up") : L.T("sftp.panel.noFolder", "No folder is open"));
        _profileButton.IsEnabled = hasFolder;
        _actions.IsVisible = _profile is not null;
        _addFirst.IsVisible = hasFolder && _profile is null;
        if (_profile is null && _work is null)
        {
            _message.Text = hasFolder
                ? L.T("sftp.panel.intro", "Set up the site's server (SFTP or FTPS): from then on only changed files travel there and back. Before any transfer — a list of exactly what will happen.")
                : L.T("sftp.panel.openFolder", "Open the site's folder to sync it with a server.");
        }
        else if (_profile is not null && _preview is null && _work is null)
        {
            _message.Text = L.T("sftp.panel.ready", "{0}. “Compare” shows what has changed.", Describe(_profile));
        }
    }

    public Task CompareFromCommandAsync(SyncDirection direction) => CompareAsync(direction);

    public Task AddProfileFromCommandAsync() => EditProfileAsync(null);

    public void CancelWork() => _work?.Cancel();

    // ---------- profiles ----------

    private void OpenProfileMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var profile in _plugin.ProfilesOfFolder())
        {
            var item = new MenuItem { Header = $"{profile.Name}   {Describe(profile)}" };
            var chosen = profile;
            item.Click += (_, _) =>
            {
                if (_profile != chosen)
                {
                    _profile = chosen;
                    ClearPreview();
                    Refresh();
                }
            };
            menu.Items.Add(item);
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        var add = new MenuItem { Header = L.T("sftp.panel.addServerMenu", "Add Server…") };
        add.Click += (_, _) => _ = EditProfileAsync(null);
        menu.Items.Add(add);
        menu.ShowAt(_profileButton);
    }

    private async Task EditProfileAsync(SyncProfile? existing)
    {
        if (_plugin.Host.RootFolder is not { } folder || _work is not null)
        {
            return;
        }

        var isNew = existing is null;
        var profile = existing ?? new SyncProfile { LocalRoot = folder, Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) };
        var places = profile.Places;
        var dialog = new ProfileDialog(profile, isNew, _plugin.Secrets, ConnectForDialogAsync);
        var result = await dialog.ShowDialog<ProfileDialogResult>(_plugin.Host.Window);
        switch (result)
        {
            case ProfileDialogResult.Saved:
                if (isNew)
                {
                    _plugin.Store.Profiles.Add(profile);
                }

                if (!isNew && profile.Places != places)
                {
                    _plugin.Store.ForgetBase(profile);
                }

                _plugin.Store.Save();
                _plugin.ProfileChanged(profile);
                _profile = profile;
                ClearPreview();
                break;
            case ProfileDialogResult.Deleted:
                _plugin.Secrets.Delete(profile.SecretKey);
                _plugin.Store.Remove(profile);
                _profile = null;
                ClearPreview();
                break;
            default:
                if (isNew)
                {
                    _plugin.Secrets.Delete(profile.SecretKey); // typed for "Проверить", then cancelled
                }

                break;
        }

        Refresh();
    }

    /// <summary>The profile dialog browses the server: same trust question, no password prompt (it is in the form).</summary>
    private async Task<IRemoteFiles> ConnectForDialogAsync(SyncProfile profile, CancellationToken cancellation)
    {
        while (true)
        {
            try
            {
                return await Task.Run(() => SftpPlugin.Transport.RemoteConnectors.For(profile, _plugin.KnownHosts, _plugin.Secrets).ConnectAsync(cancellation), cancellation);
            }
            catch (UntrustedServerException ex)
            {
                if (!await _plugin.Login.AskTrustAsync(ex))
                {
                    throw new OperationCanceledException();
                }
            }
        }
    }

    // ---------- compare and run ----------

    private async Task CompareAsync(SyncDirection direction)
    {
        if (_profile is not { } profile || _work is not null)
        {
            return;
        }

        if (profile.Problem() is { } problem)
        {
            _message.Text = L.T("sftp.panel.settingsProblem", "Server settings: {0}.", problem);
            return;
        }

        if (!Directory.Exists(profile.LocalRoot))
        {
            _message.Text = L.T("sftp.panel.noLocal", "There is no local folder {0}.", profile.LocalRoot);
            return;
        }

        if (_plugin.Host.HasUnsavedFiles)
        {
            var answer = await new ConfirmDialog(L.T("sftp.panel.unsaved.title", "There Are Unsaved Files"),
                L.T("sftp.panel.unsaved.text", "Unsaved edits do not reach the server. Save all files before comparing?"),
                L.T("sftp.panel.unsaved.saveAll", "Save All"), L.T("sftp.panel.unsaved.continue", "Continue Without Saving")).ShowDialog<ConfirmResult>(_plugin.Host.Window);
            if (answer == ConfirmResult.Cancel)
            {
                return;
            }

            if (answer == ConfirmResult.Save)
            {
                await _plugin.Host.SaveAllAsync();
            }
        }

        ClearPreview();
        var preview = await WorkAsync(L.T("sftp.panel.comparing", "Comparing with the server…"), token => _plugin.Login.RunAsync(profile, () => _plugin.Service.CompareAsync(profile, direction, token)));
        if (preview is null)
        {
            return;
        }

        ShowPreview(preview);
    }

    private void ShowPreview(SyncPreview preview, SyncResult? last = null)
    {
        _preview = preview;
        _rows.Clear();
        var plan = preview.Plan;
        var failed = last?.Failed.Where(f => f.Action.Path.Length > 0).ToDictionary(f => f.Action.Path, f => f.Reason, StringComparer.Ordinal)
                     ?? new Dictionary<string, string>(StringComparer.Ordinal);

        void Group(string title, IEnumerable<SyncAction> actions)
        {
            var list = actions.ToList();
            if (list.Count == 0)
            {
                return;
            }

            _rows.Add(PreviewRow.Header($"{title} — {list.Count}"));
            foreach (var action in list)
            {
                _rows.Add(PreviewRow.For(action, failed.GetValueOrDefault(action.Path)));
            }
        }

        Group(L.T("sftp.group.conflicts", "Conflicts: choose whose version"), plan.Of(SyncActionKind.Conflict));
        Group(L.T("sftp.group.upload", "To be uploaded to the server"), plan.Of(SyncActionKind.Upload));
        Group(L.T("sftp.group.download", "To be downloaded from the server"), plan.Of(SyncActionKind.Download));
        Group(L.T("sftp.group.verify", "Compare the contents"), plan.Of(SyncActionKind.Verify));
        Group(L.T("sftp.group.deleteRemote", "To be deleted on the server"), plan.Of(SyncActionKind.DeleteRemote));
        Group(L.T("sftp.group.deleteLocal", "To be deleted on your side"), plan.Of(SyncActionKind.DeleteLocal));

        var deletes = plan.Actions.Count(a => a.IsDelete);
        _allowDeletes.IsVisible = deletes > 0;
        _allowDeletes.IsChecked = false;
        _allowDeletes.Content = L.T("sftp.panel.allowDeletes.count", "Delete files ({0}) — skipped without the check box", deletes);

        var direction = preview.Direction switch
        {
            SyncDirection.Upload => L.T("sftp.direction.upload", " (upload only)"),
            SyncDirection.Download => L.T("sftp.direction.download", " (download only)"),
            _ => "",
        };
        var unsafeNote = plan.UnsafeRemotePaths.Count > 0
            ? L.T("sftp.panel.unsafeNames", " Names from the server that Windows does not allow, or that differ only in case, were skipped: {0} (for example, {1}).", plan.UnsafeRemotePaths.Count, plan.UnsafeRemotePaths[0])
            : "";
        if (plan.NotSeen.Count > 0)
        {
            unsafeNote += L.T("sftp.panel.notSeen", " Left alone, because their folder is a link or cannot be read: {0} (for example, {1}).", plan.NotSeen.Count, plan.NotSeen[0]);
        }

        var forget = plan.Of(SyncActionKind.Forget).Count();
        if (plan.Actions.Count == forget)
        {
            if (forget > 0)
            {
                _ = _plugin.Service.RunAsync(preview.Profile, plan.Actions, false, null, CancellationToken.None); // only the base changes
            }

            _rows.Clear();
            // After a run the preview's counts and time are out of date: only the summary.
            _message.Text = last is null
                ? L.T("sftp.panel.allSame", "Everything matches{0}. Files on your side: {1}, on the server: {2}; {3:0.0} s.{4}", direction, preview.LocalFiles, preview.RemoteFiles, preview.Elapsed.TotalSeconds, unsafeNote)
                : L.T("sftp.panel.done", "Done: {0}.{1}", SyncService.Summary(last), unsafeNote);
            _runArea.IsVisible = false;
            return;
        }

        _message.Text = last is null
            ? L.T("sftp.panel.preview", "Preview{0}. Files on your side: {1}, on the server: {2}; compared in {3:0.0} s. Nothing changes until you click “Run”.{4}", direction, preview.LocalFiles, preview.RemoteFiles, preview.Elapsed.TotalSeconds, unsafeNote)
            : L.T("sftp.panel.partly", "Done: {0}. Below — what was not done; “Run” tries again.{1}", SyncService.Summary(last), unsafeNote);
        _runArea.IsVisible = true;
        UpdateRunButton();
    }

    private IReadOnlyList<SyncAction> ChosenActions() =>
        _rows.Where(r => !r.IsHeader).Select(r => r.Chosen).OfType<SyncAction>()
            .Where(a => !a.IsDelete || _allowDeletes.IsChecked == true)
            .Concat(_preview?.Plan.Of(SyncActionKind.Forget) ?? [])
            .ToList();

    private void UpdateRunButton()
    {
        var chosen = ChosenActions().Count(a => a.Kind != SyncActionKind.Forget);
        _run.Content = chosen == 0 ? L.T("sftp.panel.nothingToRun", "Nothing to Run") : L.T("sftp.panel.run", "Run ({0})", chosen);
        _run.IsEnabled = chosen > 0 && _work is null;
    }

    private async Task RunAsync()
    {
        if (_preview is not { } preview || _work is not null)
        {
            return;
        }

        var actions = ChosenActions();
        var allowDeletes = _allowDeletes.IsChecked == true;
        var total = actions.Count(a => a.Kind != SyncActionKind.Forget);
        // Created here, on the UI thread: reports come back to it.
        var progress = new Progress<SyncProgress>(p =>
        {
            if (_work is null)
            {
                return; // a late report after the end
            }

            _progress.IsIndeterminate = false;
            _progress.Maximum = Math.Max(1, p.Total);
            _progress.Value = p.Done;
            _message.Text = L.T("sftp.panel.running", "Running: {0} of {1} — {2}", p.Done, p.Total, p.Path);
        });
        var result = await WorkAsync(L.T("sftp.panel.running.start", "Running: 0 of {0}…", total), token =>
            _plugin.Login.RunAsync(preview.Profile, () => _plugin.Service.RunAsync(preview.Profile, actions, allowDeletes, progress, token)));
        if (result is null)
        {
            return;
        }

        if (result.Done.Any(a => a.Kind is SyncActionKind.Download or SyncActionKind.DeleteLocal))
        {
            await _plugin.Host.ReloadOpenFilesFromDiskAsync();
        }

        // What is left: failures, verified-different files, skipped deletions, untouched conflicts.
        var done = result.Done.Select(a => a.Path).ToHashSet(StringComparer.Ordinal);
        var newConflicts = result.NewConflicts.ToDictionary(a => a.Path, StringComparer.Ordinal);
        var left = preview.Plan.Actions
            .Where(a => a.Kind != SyncActionKind.Forget && !done.Contains(a.Path))
            .Select(a => newConflicts.GetValueOrDefault(a.Path) ?? a)
            .ToList();
        var leftPlan = new SyncPlan(left, [], preview.Plan.UnsafeRemotePaths) { NotSeen = preview.Plan.NotSeen };
        ShowPreview(new SyncPreview
        {
            Profile = preview.Profile,
            Plan = leftPlan,
            Direction = preview.Direction,
            LocalFiles = preview.LocalFiles,
            RemoteFiles = preview.RemoteFiles,
            Elapsed = preview.Elapsed,
        }, result);
        _plugin.Host.SetStatus(L.T("sftp.panel.status", "Sync “{0}”: {1}", preview.Profile.Name, SyncService.Summary(result)));
    }

    /// <summary>Runs a server operation with progress, cancel and errors in the message line.</summary>
    private async Task<T?> WorkAsync<T>(string message, Func<CancellationToken, Task<T?>> operation) where T : class
    {
        _work = new CancellationTokenSource();
        _message.Text = message;
        _progress.IsVisible = true;
        _progress.IsIndeterminate = true;
        _cancel.IsVisible = true;
        _actions.IsEnabled = false;
        _run.IsEnabled = false;
        try
        {
            return await Task.Run(() => operation(_work.Token));
        }
        catch (OperationCanceledException)
        {
            _message.Text = L.T("sftp.panel.cancelled", "Cancelled.");
            return null;
        }
        catch (Exception ex)
        {
            _message.Text = ex.Message;
            return null;
        }
        finally
        {
            _work.Dispose();
            _work = null;
            _progress.IsVisible = false;
            _cancel.IsVisible = false;
            _actions.IsEnabled = true;
            UpdateRunButton();
        }
    }

    /// <summary>Downloads the server's version into memory and shows how it differs from yours, in an editor tab.</summary>
    private async Task ShowDiffAsync(PreviewRow row)
    {
        if (row.Action is not { } action || _preview?.Profile is not { } profile || _work is not null)
        {
            return;
        }

        var keep = _message.Text;
        var text = await WorkAsync(L.T("sftp.panel.downloadingForDiff", "Downloading the server version to compare…"), token =>
            _plugin.Login.RunAsync(profile, () => _plugin.Service.ConflictDiffAsync(profile, action, token)));
        _message.Text = keep;
        if (text is not null)
        {
            _plugin.Host.OpenDiff($"sync-diff:{profile.Id}:{action.Path}", L.T("sftp.panel.diffTitle", "{0} — server ↔ yours", row.FileName),
                SyncPaths.ToLocal(profile.LocalRoot, action.Path), text);
        }
    }

    private void ClearPreview()
    {
        _preview = null;
        _rows.Clear();
        _runArea.IsVisible = false;
    }

    // ---------- rows ----------

    private Control RowView(PreviewRow row)
    {
        if (row.IsHeader)
        {
            return new TextBlock { Text = row.HeaderText, Classes = { "header" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("16,*,Auto"), Height = 24, Background = Brushes.Transparent };
        // What happens to the file, as a drawn icon in the action's color.
        var glyph = row.Icon is { } icon
            ? Icons.View(icon, 13, row.GlyphBrush)
            : new TextBlock { Text = row.Glyph, Foreground = row.GlyphBrush, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        name.Children.Add(new TextBlock { Text = row.FileName, VerticalAlignment = VerticalAlignment.Center });
        var note = new TextBlock
        {
            Text = row.Error ?? row.Folder,
            Classes = { "caption" },
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (row.Error is not null)
        {
            note.Foreground = PreviewRow.DeleteBrush;
        }

        name.Children.Add(note);
        Grid.SetColumn(name, 1);
        grid.Children.Add(glyph);
        grid.Children.Add(name);
        var hint = row.IsConflict ? L.T("sftp.row.hint.conflict", "\nDouble click — the differences") : L.T("sftp.row.hint.open", "\nDouble click — open");
        ToolTip.SetTip(grid, (row.Error is null ? $"{row.Action!.Path}\n{row.Tip}" : L.T("sftp.row.tip.error", "{0}\n{1}\nError: {2}", row.Action!.Path, row.Tip, row.Error)) + hint);

        if (row.IsConflict)
        {
            var choice = new Button { Classes = { "flat", "small" }, Content = row.ChoiceText, Padding = new Thickness(6, 0), Height = 20 };
            ToolTip.SetTip(choice, L.T("sftp.row.choice.tip", "Whose version stays"));
            choice.Click += (_, _) =>
            {
                var menu = new MenuFlyout();
                var compare = new MenuItem { Header = L.T("sftp.row.showDiff", "Show the Differences") };
                compare.Click += (_, _) => _ = ShowDiffAsync(row);
                menu.Items.Add(compare);
                menu.Items.Add(new Separator());
                foreach (var (value, text) in new (ConflictChoice?, string)[]
                         {
                             (ConflictChoice.KeepLocal, row.Action!.Local is null ? L.T("sftp.row.keepMine.delete", "Keep Mine (delete on the server)") : L.T("sftp.row.keepMine.upload", "Keep Mine (upload)")),
                             (ConflictChoice.KeepRemote, row.Action.Remote is null ? L.T("sftp.row.takeServer.delete", "Take the Server's (delete on my side)") : L.T("sftp.row.takeServer.download", "Take the Server's (download)")),
                             (null, L.T("sftp.row.leave", "Leave Alone")),
                         })
                {
                    var item = new MenuItem { Header = text };
                    item.Click += (_, _) =>
                    {
                        row.Choice = value;
                        choice.Content = row.ChoiceText;
                        UpdateRunButton();
                    };
                    menu.Items.Add(item);
                }

                menu.ShowAt(choice);
            };
            Grid.SetColumn(choice, 2);
            grid.Children.Add(choice);
        }

        grid.DoubleTapped += (_, _) =>
        {
            if (row.IsConflict)
            {
                _ = ShowDiffAsync(row);
            }
            else if (row.Action is { } action && _profile is { } profile)
            {
                var local = SyncPaths.ToLocal(profile.LocalRoot, action.Path);
                if (File.Exists(local))
                {
                    _ = _plugin.Host.OpenFileAsync(local);
                }
            }
        };
        return grid;
    }

    private static string Describe(SyncProfile profile)
    {
        var protocol = profile.Protocol switch
        {
            SyncProtocol.Sftp => "SFTP",
            SyncProtocol.FtpsImplicit => L.T("sftp.profile.ftpsImplicit", "FTPS implicit"),
            _ => "FTPS",
        };
        var root = profile.RemoteRoot.Length == 0 ? "" : ":" + profile.RemoteRoot;
        return $"{protocol} {profile.User}@{profile.Host}{root}" + (profile.UploadOnSave ? L.T("sftp.panel.uploadOnSave", ", upload on save") : "");
    }

    private static Button Flat(string icon, string text, string tip, Action click)
    {
        var button = new Button { Classes = { "flat", "small" }, Content = Icons.WithText(icon, text), Margin = new Thickness(0, 0, 2, 2) };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private static Button IconButton(string icon, string tip, Action click)
    {
        var button = new Button { Classes = { "icon" }, Content = Icons.View(icon, 16) };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }
}
