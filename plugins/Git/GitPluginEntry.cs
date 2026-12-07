using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Input;
using GitPlugin.Core;
using GitPlugin.Views;
using Atoll.Sdk;

namespace GitPlugin;

/// <summary>
/// Git as a plugin: the "Git" tab of the left island, the history view, palette commands and
/// branch names for the terminal. Holds the repository of the open folder and what the views share.
/// Works through the installed git command line.
/// </summary>
public sealed class GitPluginEntry : IIdePlugin
{
    private const string HistoryKey = "git.history";

    private readonly List<IDisposable> _registrations = new();
    private GitNamesCache _terminalNames = new();
    private IIdeHost? _host;
    private GitPanel? _panel;
    private HistoryView? _history;
    private ISidePanel? _side;
    private bool _syncBusy;
    private TreeMarksProvider? _marks;
    private EditorGutter? _gutter;

    internal IIdeHost Host => _host ?? throw new InvalidOperationException("The git plugin is not active");

    /// <summary>The open folder; null also after the plugin was turned off.</summary>
    internal string? RootFolder => _host?.RootFolder;

    /// <summary>Repository of the open folder, or null (no folder, not a repository, no git).</summary>
    internal GitClient? Git { get; private set; }

    /// <summary>Last status shown in the Git tab (also shown in the file tree).</summary>
    internal GitStatus? Status
    {
        get => _status;
        set
        {
            _status = value;
            if (value is not null)
            {
                _marks?.ShowStatus(value);
            }
        }
    }

    private GitStatus? _status;

    public void Activate(IIdeHost host)
    {
        _host = host;

        // The panel is built the first time the tab is opened: nothing to pay for at startup.
        _side = host.AddSidePanel(new SidePanelOptions
        {
            Id = "git", Title = "Git", ToolTip = "Ctrl+Shift+G", Icon = Atoll.Sdk.UI.Icons.Git,
            CreateContent = () => EnsurePanel(), Shown = () => _ = EnsurePanel().RefreshAsync(),
        });
        _registrations.Add(_side);

        void Command(string title, KeyGesture? gesture, Action action) =>
            _registrations.Add(host.AddCommand(title, gesture, action));

        Command("Git: показать изменения", new KeyGesture(Key.G, KeyModifiers.Control | KeyModifiers.Shift), Show);
        Command("Git: коммит", null, () =>
        {
            Show();
            EnsurePanel().FocusCommitMessage();
        });
        Command("Git: добавить все в индекс", null, () => _ = EnsurePanel().StageAllAsync());
        Command("Git: история и граф веток", null, () => _ = OpenHistoryAsync());
        Command("Git: переключить или создать ветку", null, () =>
        {
            Show();
            EnsurePanel().OpenBranches();
        });
        Command("Git: pull — забрать изменения", null, () => _ = SyncAsync("pull"));
        Command("Git: push — отправить коммиты", null, () => _ = SyncAsync("push"));
        Command("Git: fetch — проверить сервер", null, () => _ = SyncAsync("fetch"));
        Command("Git: авторы строк (blame) — показать или скрыть", null, () => _ = _gutter?.ToggleBlameAsync());

        _marks = new TreeMarksProvider(this);
        _registrations.Add(host.AddFileDecorations(_marks));
        _gutter = new EditorGutter(this);
        _gutter.Attach(host.Editor);
        _marks.Changed += () => _gutter?.OnStatusChanged();

        _terminalNames = new GitNamesCache(host.IsTrusted);
        host.RootFolderChanged += OnRootFolderChanged;
        host.TrustChanged += OnRootFolderChanged; // trusted now: git starts; trust taken away: it stops
        host.FileSaved += OnFileSaved;
        host.WindowActivated += OnWindowActivated;
        host.FilesChangedOnDisk += OnWindowActivated;
        host.SetTerminalGitNames(_terminalNames);

        if (host.RootFolder is not null)
        {
            _ = DetectRepositoryAsync();
        }
    }

    public void Deactivate()
    {
        if (_host is not { } host)
        {
            return;
        }

        host.RootFolderChanged -= OnRootFolderChanged;
        host.TrustChanged -= OnRootFolderChanged;
        host.FileSaved -= OnFileSaved;
        host.WindowActivated -= OnWindowActivated;
        host.FilesChangedOnDisk -= OnWindowActivated;
        host.SetTerminalGitNames(null);
        host.CloseView(HistoryKey);

        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _registrations.Clear();
        _panel = null;
        _history = null;
        _side = null;
        _marks = null;
        _gutter?.Detach();
        _gutter = null;
        Git = null;
        Status = null;
        _host = null;
    }

    private bool IsActive => _host is not null;

    private GitPanel EnsurePanel() => _panel ??= new GitPanel { Owner = this };

    private void Show() => _side?.Show();

    // ---------- Host events ----------

    private void OnRootFolderChanged() => _ = DetectRepositoryAsync();

    // Files may change outside the IDE (terminal, another editor), or by saving: refresh what is visible.
    private void OnFileSaved(string path) => _ = RefreshPanelIfVisibleAsync();

    // Also when files are created, deleted or renamed outside the IDE while the window is not left.
    private void OnWindowActivated() => _ = RefreshPanelIfVisibleAsync();

    /// <summary>The file tree's marks: after anything that may change the status.</summary>
    internal void RefreshTreeMarks() => _marks?.RefreshSoon();

    /// <summary>Files git reports as conflicted (full paths), from the last status.</summary>
    internal IReadOnlySet<string> ConflictPaths => _marks?.Conflicts ?? new HashSet<string>();

    /// <summary>
    /// The open folder is not trusted: git does not run there at all — a folder from elsewhere could run
    /// programs through its .git/config, hooks or filters (docs/SECURITY.md, S1 and S3).
    /// </summary>
    internal bool IsUntrusted => Host.RootFolder is { } folder && !Host.IsTrusted(folder);

    /// <summary>The user pressed "Доверять папке" in the Git tab.</summary>
    internal void TrustFolder() => Host.TrustRootFolder();

    /// <summary>Called when a folder is opened or its trust changes: finds the repository that contains it.</summary>
    private async Task DetectRepositoryAsync()
    {
        var folder = Host.RootFolder;
        Git = null;
        Status = null;
        _panel?.Clear();
        _marks?.Clear();

        if (folder is not null && Host.IsTrusted(folder))
        {
            var root = await GitClient.FindRepositoryRootAsync(folder);
            if (!IsActive || Host.RootFolder != folder)
            {
                return; // another folder was opened meanwhile, or the plugin was turned off
            }

            Git = root is null ? null : new GitClient(root);
        }

        await RefreshPanelIfVisibleAsync();
        await RefreshHistoryIfOpenAsync();
    }

    internal Task RefreshPanelIfVisibleAsync()
    {
        // The tree asks git itself (it also needs the ignored files); the tab, when visible, passes on
        // the status it reads, so the tree follows stage/commit/switch made there at once.
        RefreshTreeMarks();
        _ = _gutter?.RefreshAsync();
        return _side?.IsVisible == true && _panel is { } panel ? panel.RefreshAsync() : Task.CompletedTask;
    }

    // ---------- History ----------

    internal async Task OpenHistoryAsync()
    {
        if (Git is null)
        {
            Host.SetStatus("Папка не в git-репозитории");
            return;
        }

        _history ??= new HistoryView { Owner = this };
        Host.OpenView(HistoryKey, "История Git", _history);
        await _history.LoadAsync();
    }

    /// <summary>Reloads the history if its tab is open (after commit, switch, pull...).</summary>
    internal Task RefreshHistoryIfOpenAsync() =>
        _history is { } history && _host?.IsViewOpen(HistoryKey) == true ? history.LoadAsync() : Task.CompletedTask;

    // ---------- Shared by the views ----------

    /// <summary>Opens a diff produced by git in a read-only editor tab.</summary>
    internal void OpenDiff(string key, string title, string gitPath, string diff)
    {
        if (Git is { } git)
        {
            Host.OpenDiff(key, title, git.FullPath(gitPath), diff);
        }
    }

    /// <summary>Shows the result of a git command and refreshes the Git tab and the history.</summary>
    internal async Task AfterGitChangeAsync(GitResult result, string successText)
    {
        if (_panel is { } panel)
        {
            await panel.RefreshAsync();
            panel.SetMessage(result.Success ? successText : result.Message);
        }

        if (result.Success && IsActive)
        {
            Host.SetStatus(successText);
        }

        await RefreshHistoryIfOpenAsync();
    }

    // ---------- Fetch / pull / push ----------

    internal async Task SyncAsync(string operation)
    {
        if (Git is not { } git || _syncBusy)
        {
            return;
        }

        if (operation == "pull" && Host.HasUnsavedFiles)
        {
            _panel?.SetMessage("Сначала сохраните файлы: pull может изменить их на диске");
            return;
        }

        _syncBusy = true;
        var (progress, done) = operation switch
        {
            "fetch" => ("Получаю изменения с сервера (fetch)…", "Fetch выполнен"),
            "pull" => ("Забираю изменения (pull)…", "Pull выполнен"),
            _ => ("Отправляю коммиты (push)…", "Push выполнен"),
        };
        _panel?.SetMessage(progress);
        _history?.SetStatus(progress);

        try
        {
            GitResult result;
            if (operation == "fetch")
            {
                result = await git.FetchAsync();
            }
            else if (operation == "pull")
            {
                result = await git.PullAsync();
            }
            else
            {
                var status = Status ?? await git.GetStatusAsync();
                result = await git.PushAsync(status.Branch, status.Upstream is not null);
            }

            await AfterGitChangeAsync(result, done);
            _history?.SetStatus(result.Success ? done : result.Message);
            if (result.Success && operation == "pull" && IsActive)
            {
                await Host.ReloadOpenFilesFromDiskAsync();
            }
        }
        catch (OperationCanceledException)
        {
            _panel?.SetMessage("Сервер не ответил за 10 минут, операция прервана");
        }
        finally
        {
            _syncBusy = false;
        }
    }
}
