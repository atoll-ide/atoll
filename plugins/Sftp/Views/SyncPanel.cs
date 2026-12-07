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
        ToolTip.SetTip(_profileButton, "Сервер: выбрать, добавить");
        _profileButton.Click += (_, _) => OpenProfileMenu();

        var edit = IconButton("⚙", "Настройки сервера", () => _ = EditProfileAsync(_profile));
        var header = new DockPanel();
        DockPanel.SetDock(edit, Dock.Right);
        header.Children.Add(edit);
        header.Children.Add(_profileButton);

        _actions = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        _actions.Children.Add(Flat("⇅ Сравнить", "Что изменилось у вас и на сервере — в обе стороны. Ничего не меняется, пока не нажмёте «Выполнить»", () => _ = CompareAsync(SyncDirection.Both)));
        _actions.Children.Add(Flat("↑ Отправить", "Только ваши изменения — на сервер (с предпросмотром)", () => _ = CompareAsync(SyncDirection.Upload)));
        _actions.Children.Add(Flat("↓ Забрать", "Только изменения с сервера — к вам (с предпросмотром)", () => _ = CompareAsync(SyncDirection.Download)));

        _addFirst = new Button { Classes = { "primary" }, Content = "Добавить сервер…", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        _addFirst.Click += (_, _) => _ = EditProfileAsync(null);

        _message = new TextBlock { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6) };

        _progress = new ProgressBar { Height = 4, MinHeight = 4, IsVisible = false, Margin = new Thickness(2, 0, 2, 4) };
        _cancel = new Button { Classes = { "flat", "small" }, Content = "Отмена", IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
        _cancel.Click += (_, _) => _work?.Cancel();

        _list = new ListBox
        {
            Classes = { "tree" },
            ItemsSource = _rows,
            ItemTemplate = new FuncDataTemplate<PreviewRow>((row, _) => row is null ? new Panel() : RowView(row)),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);

        _allowDeletes = new CheckBox { Content = "Удалять файлы", IsVisible = false };
        ToolTip.SetTip(_allowDeletes, "Без этой галочки удаления пропускаются: файлы остаются с обеих сторон");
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
        _profileName.Text = _profile?.Name ?? (hasFolder ? "Сервер не настроен" : "Папка не открыта");
        _profileButton.IsEnabled = hasFolder;
        _actions.IsVisible = _profile is not null;
        _addFirst.IsVisible = hasFolder && _profile is null;
        if (_profile is null && _work is null)
        {
            _message.Text = hasFolder
                ? "Укажите сервер сайта (SFTP или FTPS): дальше туда и обратно будут ходить только изменённые файлы. Перед любой передачей — список, что именно произойдёт."
                : "Откройте папку сайта, чтобы синхронизировать её с сервером.";
        }
        else if (_profile is not null && _preview is null && _work is null)
        {
            _message.Text = $"{Describe(_profile)}. «Сравнить» покажет, что изменилось.";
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

        var add = new MenuItem { Header = "Добавить сервер…" };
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
        var dialog = new ProfileDialog(profile, isNew, _plugin.Secrets, ConnectForDialogAsync);
        var result = await dialog.ShowDialog<ProfileDialogResult>(_plugin.Host.Window);
        switch (result)
        {
            case ProfileDialogResult.Saved:
                if (isNew)
                {
                    _plugin.Store.Profiles.Add(profile);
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
            _message.Text = $"Настройки сервера: {problem}.";
            return;
        }

        if (!Directory.Exists(profile.LocalRoot))
        {
            _message.Text = $"Нет локальной папки {profile.LocalRoot}.";
            return;
        }

        if (_plugin.Host.HasUnsavedFiles)
        {
            var answer = await new ConfirmDialog("Есть несохранённые файлы",
                "Несохранённые правки не попадут на сервер. Сохранить все файлы перед сравнением?",
                "Сохранить все", "Продолжить без сохранения").ShowDialog<ConfirmResult>(_plugin.Host.Window);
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
        var preview = await WorkAsync("Сравниваю с сервером…", token => _plugin.Login.RunAsync(profile, () => _plugin.Service.CompareAsync(profile, direction, token)));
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

        Group("Конфликты: выберите, чья версия", plan.Of(SyncActionKind.Conflict));
        Group("Отправится на сервер", plan.Of(SyncActionKind.Upload));
        Group("Скачается с сервера", plan.Of(SyncActionKind.Download));
        Group("Сравнить содержимое", plan.Of(SyncActionKind.Verify));
        Group("Удалится на сервере", plan.Of(SyncActionKind.DeleteRemote));
        Group("Удалится у вас", plan.Of(SyncActionKind.DeleteLocal));

        var deletes = plan.Actions.Count(a => a.IsDelete);
        _allowDeletes.IsVisible = deletes > 0;
        _allowDeletes.IsChecked = false;
        _allowDeletes.Content = $"Удалять файлы ({deletes}) — без галочки пропускаются";

        var direction = preview.Direction switch
        {
            SyncDirection.Upload => " (только отправка)",
            SyncDirection.Download => " (только забрать)",
            _ => "",
        };
        var unsafeNote = plan.UnsafeRemotePaths.Count > 0
            ? $" Пропущено имён с сервера, недопустимых в Windows: {plan.UnsafeRemotePaths.Count} (например, {plan.UnsafeRemotePaths[0]})."
            : "";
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
                ? $"Всё совпадает{direction}. Файлов у вас: {preview.LocalFiles}, на сервере: {preview.RemoteFiles}; {preview.Elapsed.TotalSeconds:0.0} с.{unsafeNote}"
                : $"Готово: {SyncService.Summary(last)}.{unsafeNote}";
            _runArea.IsVisible = false;
            return;
        }

        _message.Text = last is null
            ? $"Предпросмотр{direction}. Файлов у вас: {preview.LocalFiles}, на сервере: {preview.RemoteFiles}; сравнение {preview.Elapsed.TotalSeconds:0.0} с. Ничего не изменится, пока не нажмёте «Выполнить».{unsafeNote}"
            : $"Сделано: {SyncService.Summary(last)}. Ниже — что не выполнено; «Выполнить» попробует ещё раз.{unsafeNote}";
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
        _run.Content = chosen == 0 ? "Нечего выполнять" : $"Выполнить ({chosen})";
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
            _message.Text = $"Выполняю: {p.Done} из {p.Total} — {p.Path}";
        });
        var result = await WorkAsync($"Выполняю: 0 из {total}…", token =>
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
        var leftPlan = new SyncPlan(left, [], preview.Plan.UnsafeRemotePaths);
        ShowPreview(new SyncPreview
        {
            Profile = preview.Profile,
            Plan = leftPlan,
            Direction = preview.Direction,
            LocalFiles = preview.LocalFiles,
            RemoteFiles = preview.RemoteFiles,
            Elapsed = preview.Elapsed,
        }, result);
        _plugin.Host.SetStatus($"Синхронизация «{preview.Profile.Name}»: {SyncService.Summary(result)}");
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
            _message.Text = "Отменено.";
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
        var text = await WorkAsync("Скачиваю серверную версию для сравнения…", token =>
            _plugin.Login.RunAsync(profile, () => _plugin.Service.ConflictDiffAsync(profile, action, token)));
        _message.Text = keep;
        if (text is not null)
        {
            _plugin.Host.OpenDiff($"sync-diff:{profile.Id}:{action.Path}", $"{row.FileName} — сервер ↔ у вас",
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
        var glyph = new TextBlock
        {
            Text = row.Glyph,
            Foreground = row.GlyphBrush,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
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
        var hint = row.IsConflict ? "\nДвойной клик — различия версий" : "\nДвойной клик — открыть";
        ToolTip.SetTip(grid, (row.Error is null ? $"{row.Action!.Path}\n{row.Tip}" : $"{row.Action!.Path}\n{row.Tip}\nОшибка: {row.Error}") + hint);

        if (row.IsConflict)
        {
            var choice = new Button { Classes = { "flat", "small" }, Content = row.ChoiceText, Padding = new Thickness(6, 0), Height = 20 };
            ToolTip.SetTip(choice, "Чья версия останется");
            choice.Click += (_, _) =>
            {
                var menu = new MenuFlyout();
                var compare = new MenuItem { Header = "Показать различия" };
                compare.Click += (_, _) => _ = ShowDiffAsync(row);
                menu.Items.Add(compare);
                menu.Items.Add(new Separator());
                foreach (var (value, text) in new (ConflictChoice?, string)[]
                         {
                             (ConflictChoice.KeepLocal, row.Action!.Local is null ? "Оставить мою (удалить на сервере)" : "Оставить мою (отправить)"),
                             (ConflictChoice.KeepRemote, row.Action.Remote is null ? "Взять с сервера (удалить у меня)" : "Взять с сервера (скачать)"),
                             (null, "Не трогать"),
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
            SyncProtocol.FtpsImplicit => "FTPS неявный",
            _ => "FTPS",
        };
        var root = profile.RemoteRoot.Length == 0 ? "" : ":" + profile.RemoteRoot;
        return $"{protocol} {profile.User}@{profile.Host}{root}" + (profile.UploadOnSave ? ", отправка при сохранении" : "");
    }

    private static Button Flat(string text, string tip, Action click)
    {
        var button = new Button { Classes = { "flat", "small" }, Content = text, Margin = new Thickness(0, 0, 2, 2) };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private static Button IconButton(string text, string tip, Action click)
    {
        var button = new Button { Classes = { "icon" }, Content = new TextBlock { Text = text, FontSize = 13 } };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }
}
