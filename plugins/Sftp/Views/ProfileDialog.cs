using Atoll.Core.Security;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Atoll.Sdk.UI;
using SftpPlugin.Core;

namespace SftpPlugin.Views;

/// <summary>What the profile dialog decided.</summary>
public enum ProfileDialogResult
{
    Cancel,
    Saved,
    Deleted,
}

/// <summary>
/// One server of a project, in two tabs as in JetBrains: the connection (protocol, address, login) and,
/// once connected, the folders (picked from the server's tree) and what not to sync (ticks in the tree).
/// The password goes to the Windows credential store ("Запомнить") or is kept only until the IDE closes.
/// </summary>
public sealed class ProfileDialog : IdeDialog
{
    private readonly SyncProfile _profile;
    private readonly LayeredSecretStore _secrets;

    private readonly TextBox _name = Input("Например: сайт на хостинге");
    private readonly TextBox _host = Input("example.com или 192.168.1.10");
    private readonly TextBox _port = Input("22");
    private readonly TextBox _user = Input("");
    private readonly TextBox _password = new() { Classes = { "sideInput" }, PasswordChar = '•', RevealPassword = false };
    private readonly CheckBox _remember = new() { Content = "Запомнить пароль (в «Учётных данных Windows»)", IsChecked = true };
    private readonly TextBox _keyFile = Input("C:\\Users\\…\\.ssh\\id_ed25519");
    private readonly TextBox _remoteRoot = Input("/var/www/site или public_html");
    private readonly TextBox _localRoot = Input("");
    private readonly TextBox _excludes = new()
    {
        Classes = { "sideInput" },
        AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap,
        Height = 110,
        FontFamily = new FontFamily("Cascadia Code,Consolas,Courier New"),
        FontSize = 12,
    };

    private readonly TextBox _parallel = Input("4");
    private readonly CheckBox _uploadOnSave = new() { Content = "Отправлять файл на сервер при сохранении", Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _problem;
    private readonly List<Button> _protocolButtons = new();
    private readonly List<Button> _authButtons = new();
    private readonly StackPanel _passwordRow;
    private readonly StackPanel _keyRow;
    private readonly StackPanel _authRow;
    private readonly Control _agentHint;
    private SyncProtocol _protocol;
    private SyncAuth _auth;
    private readonly Func<SyncProfile, CancellationToken, Task<IRemoteFiles>> _connect;
    private readonly StackPanel _connectionPage = new() { Spacing = 4 };
    private readonly StackPanel _foldersPage = new() { Spacing = 4 };
    private readonly List<Button> _tabButtons = new();
    private readonly RemoteTree _folderTree;
    private readonly RemoteTree _excludeTree;
    private readonly StackPanel _manualRules = new() { Spacing = 4, IsVisible = false };
    private readonly SemaphoreSlim _browsing = new(1, 1);
    private IRemoteFiles? _connection;
    private string? _connectionKey;
    private CancellationTokenSource? _connecting;
    private string? _shownRemoteRoot;

    /// <param name="connect">
    /// Connects with the profile as filled in (asking about an unknown server key); the dialog uses the
    /// connection to browse the server and closes it when it closes.
    /// </param>
    public ProfileDialog(SyncProfile profile, bool isNew, LayeredSecretStore secrets, Func<SyncProfile, CancellationToken, Task<IRemoteFiles>> connect)
        : this(profile, isNew, secrets, connect, new StackPanel(), new StackPanel { Spacing = 4 },
            new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) })
    {
    }

    private ProfileDialog(SyncProfile profile, bool isNew, LayeredSecretStore secrets, Func<SyncProfile, CancellationToken, Task<IRemoteFiles>> connect,
        StackPanel header, StackPanel body, TextBlock problem)
        : base(isNew ? "Новый сервер для синхронизации" : $"Сервер: {profile.Name}", Layout(header, body, problem))
    {
        _problem = problem;
        _profile = profile;
        _secrets = secrets;
        _connect = connect;
        _protocol = profile.Protocol;
        _auth = profile.Auth;

        _name.Text = profile.Name;
        _host.Text = profile.Host;
        _port.Text = profile.Port > 0 ? profile.Port.ToString() : "";
        _user.Text = profile.User;
        _keyFile.Text = profile.KeyFile;
        _remoteRoot.Text = profile.RemoteRoot;
        _localRoot.Text = profile.LocalRoot;
        _excludes.Text = string.Join(Environment.NewLine, profile.Excludes);
        _parallel.Text = profile.Parallel.ToString();
        _uploadOnSave.IsChecked = profile.UploadOnSave;
        if (!isNew && secrets.Get(profile.SecretKey) is not null)
        {
            _password.PlaceholderText = "сохранён — оставьте пустым, чтобы не менять";
        }

        _remember.IsChecked = isNew || secrets.IsRemembered(profile.SecretKey) || secrets.Get(profile.SecretKey) is null;

        // ---- tabs, as in JetBrains: connection | folders and exclusions ----
        header.Margin = new Thickness(0, 0, 0, 6);
        header.Children.Add(Segments(_tabButtons,
            ("Подключение", "Сервер, порт, пользователь и вход", () => ShowTab(0)),
            ("Папки и исключения", "Папка на сервере, локальная папка, что не синхронизировать", () => ShowTab(1))));
        body.Children.Add(_connectionPage);
        body.Children.Add(_foldersPage);

        // ---- connection ----
        var c = _connectionPage;
        c.Children.Add(Label("Название"));
        c.Children.Add(_name);

        c.Children.Add(Label("Протокол"));
        c.Children.Add(Segments(_protocolButtons,
            ("SFTP", "Файлы через SSH, порт 22. Лучший выбор, если хостинг даёт SSH", () => SetProtocol(SyncProtocol.Sftp)),
            ("FTPS", "FTP с шифрованием TLS (AUTH TLS), порт 21", () => SetProtocol(SyncProtocol.Ftps)),
            ("FTPS неявный", "FTP внутри TLS с первого байта, порт 990", () => SetProtocol(SyncProtocol.FtpsImplicit))));

        var hostRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,80") };
        hostRow.Children.Add(Column(Labeled("Сервер", _host), 0));
        hostRow.Children.Add(Column(Labeled("Порт", _port), 2));
        c.Children.Add(hostRow);

        c.Children.Add(Label("Пользователь"));
        c.Children.Add(_user);

        _authRow = new StackPanel { Spacing = 4 };
        _authRow.Children.Add(Label("Вход"));
        _authRow.Children.Add(Segments(_authButtons,
            ("Пароль", "Пароль пользователя на сервере", () => SetAuth(SyncAuth.Password)),
            ("Ключ SSH", "Файл закрытого ключа (OpenSSH, PuTTY .ppk, PEM)", () => SetAuth(SyncAuth.PrivateKey)),
            ("ssh-agent", "Ключи, добавленные в агент OpenSSH Windows (ssh-add): пароль не нужен и не хранится", () => SetAuth(SyncAuth.Agent))));
        c.Children.Add(_authRow);

        _keyRow = new StackPanel { Spacing = 4 };
        _keyRow.Children.Add(Label("Файл ключа"));
        _keyRow.Children.Add(WithBrowse(_keyFile, PickKeyAsync));
        c.Children.Add(_keyRow);

        _passwordRow = new StackPanel { Spacing = 4 };
        _passwordRow.Children.Add(Label("Пароль"));
        _passwordRow.Children.Add(_password);
        _passwordRow.Children.Add(_remember);
        c.Children.Add(_passwordRow);
        _agentHint = Hint("Подпишет ssh-agent Windows (служба «OpenSSH Authentication Agent»); ключ добавляется командой ssh-add. Сервер пробует ключи по очереди — держите в агенте немного ключей.");
        c.Children.Add(_agentHint);

        var connectButton = new Button { Content = "Подключиться →", Classes = { "primary" }, Margin = new Thickness(0, 16, 0, 0) };
        ToolTip.SetTip(connectButton, "Подключиться и выбрать папку на сервере");
        connectButton.Click += (_, _) => ShowTab(1);
        c.Children.Add(connectButton);

        // ---- folders and exclusions ----
        _folderTree = new RemoteTree(RemoteTree.TreeMode.PickFolder, ListAsync);
        _folderTree.FolderChosen += path =>
        {
            _remoteRoot.Text = path;
            _ = ShowExclusionsAsync();
        };
        _excludeTree = new RemoteTree(RemoteTree.TreeMode.Exclusions, ListAsync)
        {
            IsExcluded = (relative, isDirectory) => ExcludeEditor.IsExcluded(Rules(), relative, isDirectory),
            IsParentExcluded = relative => ExcludeEditor.ParentExcluded(Rules(), relative),
        };
        _excludeTree.ExclusionChanged += (relative, isDirectory, excluded) =>
            SetRules(ExcludeEditor.Set(Rules(), relative, isDirectory, excluded));
        _excludes.TextChanged += (_, _) => _excludeTree.RefreshTicks();
        _remoteRoot.LostFocus += (_, _) => _ = ShowExclusionsAsync();

        var f = _foldersPage;
        f.Children.Add(Label("Папка на сервере"));
        f.Children.Add(_remoteRoot);
        f.Children.Add(_folderTree);
        f.Children.Add(Hint("Выберите в дереве (двойной щелчок раскрывает) или впишите путь. Пусто — папка, в которую попадаете после входа."));

        f.Children.Add(Label("Локальная папка"));
        f.Children.Add(WithBrowse(_localRoot, PickFolderAsync));

        var excludesHeader = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var wordpress = new Button { Classes = { "flat", "small" }, Content = "+ WordPress" };
        ToolTip.SetTip(wordpress, "Не синхронизировать uploads, кэш и бэкапы WordPress");
        wordpress.Click += (_, _) => AddExcludes(SyncDefaults.WordPress);
        DockPanel.SetDock(wordpress, Dock.Right);
        excludesHeader.Children.Add(wordpress);
        excludesHeader.Children.Add(new TextBlock { Text = "Что синхронизировать", VerticalAlignment = VerticalAlignment.Center });
        f.Children.Add(excludesHeader);
        f.Children.Add(Hint("Снимите галочку — файл или папка не будут ни отправляться, ни скачиваться."));
        f.Children.Add(_excludeTree);

        var manualToggle = new Button { Classes = { "flat", "small" }, Content = "▸ Правила вручную", Margin = new Thickness(0, 6, 0, 0) };
        ToolTip.SetTip(manualToggle, "Шаблоны вроде «*.log» — для того, чего нет в дереве");
        manualToggle.Click += (_, _) =>
        {
            _manualRules.IsVisible = !_manualRules.IsVisible;
            manualToggle.Content = (_manualRules.IsVisible ? "▾" : "▸") + " Правила вручную";
        };
        f.Children.Add(manualToggle);
        _manualRules.Children.Add(_excludes);
        _manualRules.Children.Add(Hint("Как в .gitignore: по строке, «папка/», «*.log», «/только/от/корня», «!вернуть». Галочки в дереве пишут сюда же."));
        f.Children.Add(_manualRules);

        var parallelRow = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        _parallel.Width = 60;
        DockPanel.SetDock(_parallel, Dock.Right);
        parallelRow.Children.Add(_parallel);
        parallelRow.Children.Add(new TextBlock { Text = "Подключений одновременно (1–8)", VerticalAlignment = VerticalAlignment.Center });
        f.Children.Add(parallelRow);

        f.Children.Add(_uploadOnSave);
        f.Children.Add(Hint("Только если на сервере файл не менялся с прошлой синхронизации; иначе — сообщение, и решаете через «Сравнить». Удаления так не отправляются."));

        if (!isNew)
        {
            AddButton("Удалить", primary: false, () => _ = DeleteAsync());
        }

        AddButton("Сохранить", primary: true, Save);
        AddButton("Отмена", primary: false, Cancel);

        SetProtocol(_protocol);
        SetAuth(_auth);
        _folderTree.ShowMessage("Подключитесь — здесь появятся папки сервера.");
        _excludeTree.ShowMessage("Подключитесь — здесь появятся файлы выбранной папки.");

        // A new server starts with the connection; an existing one connects and shows its folders.
        var startTab = isNew || profile.Problem() is not null ? 0 : 1;
        Opened += (_, _) =>
        {
            ShowTab(startTab);
            if (startTab == 0)
            {
                (string.IsNullOrEmpty(_host.Text) ? _host : _name).Focus();
            }
        };
        Closed += (_, _) =>
        {
            _connecting?.Cancel();
            _ = DropConnectionAsync();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                Save();
            }
        };
    }

    // ---------- tabs and browsing ----------

    private void ShowTab(int index)
    {
        _connectionPage.IsVisible = index == 0;
        _foldersPage.IsVisible = index == 1;
        for (var i = 0; i < _tabButtons.Count; i++)
        {
            _tabButtons[i].Classes.Set("selected", i == index);
        }

        if (index == 1)
        {
            _ = EnsureConnectedAsync();
        }
    }

    /// <summary>What a connection depends on: when any of it changes, the next browse connects again.</summary>
    private static string ConnectionKey(SyncProfile p, string password) =>
        $"{p.Protocol}|{p.Host}|{p.EffectivePort}|{p.User}|{p.Auth}|{p.KeyFile}|{password.GetHashCode()}";

    private async Task EnsureConnectedAsync()
    {
        var filled = Filled();
        filled.RemoteRoot = ""; // browse from the login folder; the chosen folder is only a selection
        var problem = filled.Problem();
        if (problem is not null && problem != "не указана локальная папка")
        {
            ShowProblem(problem);
            _folderTree.ShowMessage($"Не подключиться: {problem}. Исправьте на вкладке «Подключение».");
            _excludeTree.ShowMessage("");
            return;
        }

        if (filled.Auth != SyncAuth.Agent && filled.Auth == SyncAuth.Password
            && string.IsNullOrEmpty(_password.Text) && _secrets.Get(filled.SecretKey) is null)
        {
            ShowTab(0);
            ShowProblem("Введите пароль — потом «Подключиться →».");
            _password.Focus();
            return;
        }

        var key = ConnectionKey(filled, _password.Text ?? "");
        if (_connection is not null && key == _connectionKey)
        {
            return;
        }

        await DropConnectionAsync();
        _connecting?.Cancel();
        _connecting = new CancellationTokenSource();
        var token = _connecting.Token;
        StoreSecret(filled);
        ShowProblem("Подключаюсь…", isError: false);
        _folderTree.ShowMessage("Подключаюсь…");
        _excludeTree.ShowMessage("Подключаюсь…");
        try
        {
            var connection = await _connect(filled, token);
            if (token.IsCancellationRequested)
            {
                await connection.DisposeAsync();
                return;
            }

            _connection = connection;
            _connectionKey = key;
        }
        catch (OperationCanceledException)
        {
            ShowProblem("Подключение отменено.", isError: false);
            _folderTree.ShowMessage("Подключение отменено. Вернитесь на эту вкладку, чтобы попробовать снова.");
            _excludeTree.ShowMessage("");
            return;
        }
        catch (Exception ex)
        {
            ShowProblem(ex.Message);
            _folderTree.ShowMessage($"Не удалось подключиться: {ex.Message}");
            _excludeTree.ShowMessage("Путь к папке и правила можно вписать и без подключения.");
            return;
        }

        ShowProblem($"Подключено. Папка входа: {Browser?.Root}", isError: false);
        _shownRemoteRoot = null;
        await _folderTree.ShowAsync("/", ResolvedRemoteRoot());
        await ShowExclusionsAsync();
    }

    private IRemoteBrowser? Browser => _connection as IRemoteBrowser;

    /// <summary>The server folder as typed, made absolute ("" — the login folder, "site" — inside it).</summary>
    private string ResolvedRemoteRoot()
    {
        var home = Browser?.Root ?? "/";
        var typed = (_remoteRoot.Text ?? "").Trim().Replace('\\', '/');
        return typed.Length == 0 ? home
            : typed.StartsWith('/') ? (typed.Length > 1 ? typed.TrimEnd('/') : "/")
            : SyncPaths.ToRemote(home, typed.Trim('/'));
    }

    private async Task ShowExclusionsAsync()
    {
        if (Browser is null)
        {
            return;
        }

        var root = ResolvedRemoteRoot();
        if (root == _shownRemoteRoot)
        {
            return;
        }

        _shownRemoteRoot = root;
        await _excludeTree.ShowAsync(root);
    }

    /// <summary>One request at a time: the connection is shared by both trees.</summary>
    private async Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken cancellation)
    {
        await _browsing.WaitAsync(cancellation);
        try
        {
            var browser = Browser ?? throw new IOException("нет подключения");
            return await Task.Run(() => browser.ListFolderAsync(path, cancellation), cancellation);
        }
        finally
        {
            _browsing.Release();
        }
    }

    private async Task DropConnectionAsync()
    {
        var connection = _connection;
        _connection = null;
        _connectionKey = null;
        _shownRemoteRoot = null;
        if (connection is not null)
        {
            try
            {
                await connection.DisposeAsync();
            }
            catch (Exception)
            {
                // already gone
            }
        }
    }

    private List<string> Rules() =>
        (_excludes.Text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    private void SetRules(IEnumerable<string> rules)
    {
        _excludes.Text = string.Join(Environment.NewLine, rules);
        _excludeTree.RefreshTicks();
    }

    protected override void Cancel() => Close(ProfileDialogResult.Cancel);

    private void SetProtocol(SyncProtocol protocol)
    {
        _protocol = protocol;
        for (var i = 0; i < _protocolButtons.Count; i++)
        {
            _protocolButtons[i].Classes.Set("selected", i == (int)protocol);
        }

        _port.PlaceholderText = protocol switch
        {
            SyncProtocol.Sftp => "22",
            SyncProtocol.FtpsImplicit => "990",
            _ => "21",
        };
        _authRow.IsVisible = protocol == SyncProtocol.Sftp;
        if (protocol != SyncProtocol.Sftp)
        {
            SetAuth(SyncAuth.Password);
        }
    }

    private void SetAuth(SyncAuth auth)
    {
        _auth = auth;
        for (var i = 0; i < _authButtons.Count; i++)
        {
            _authButtons[i].Classes.Set("selected", i == (int)auth);
        }

        _keyRow.IsVisible = auth == SyncAuth.PrivateKey;
        _passwordRow.IsVisible = auth != SyncAuth.Agent;
        _agentHint.IsVisible = auth == SyncAuth.Agent;
        ((TextBlock)_passwordRow.Children[0]).Text = auth == SyncAuth.PrivateKey ? "Пароль ключа (если есть)" : "Пароль";
    }

    private void AddExcludes(IEnumerable<string> rules)
    {
        var lines = (_excludes.Text ?? "").Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        foreach (var rule in rules)
        {
            if (!lines.Contains(rule))
            {
                lines.Add(rule);
            }
        }

        SetRules(lines.Where(l => l.Length > 0));
    }

    /// <summary>The form as a profile (a copy: the real one changes only on "Сохранить").</summary>
    private SyncProfile Filled()
    {
        return new SyncProfile
        {
            Id = _profile.Id,
            Name = (_name.Text ?? "").Trim() is { Length: > 0 } name ? name : (_host.Text ?? "").Trim(),
            Protocol = _protocol,
            Host = (_host.Text ?? "").Trim(),
            Port = int.TryParse(_port.Text, out var port) ? port : 0,
            User = (_user.Text ?? "").Trim(),
            Auth = _auth,
            KeyFile = (_keyFile.Text ?? "").Trim().Trim('"'),
            RemoteRoot = (_remoteRoot.Text ?? "").Trim(),
            LocalRoot = (_localRoot.Text ?? "").Trim().Trim('"'),
            Excludes = (_excludes.Text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList(),
            Parallel = int.TryParse(_parallel.Text, out var parallel) ? Math.Clamp(parallel, 1, 8) : 4,
            UploadOnSave = _uploadOnSave.IsChecked == true,
        };
    }

    private void StoreSecret(SyncProfile profile)
    {
        var typed = _password.Text ?? "";
        var remember = _remember.IsChecked == true;
        if (typed.Length > 0)
        {
            _secrets.Set(profile.SecretKey, typed, remember);
        }
        else if (_secrets.Get(profile.SecretKey) is { } kept && remember != _secrets.IsRemembered(profile.SecretKey))
        {
            _secrets.Set(profile.SecretKey, kept, remember); // only moved between the store and the session
        }
    }

    private void Save()
    {
        var filled = Filled();
        if (filled.Problem() is { } problem)
        {
            ShowProblem(problem);
            return;
        }

        StoreSecret(filled);
        Copy(filled, _profile);
        Close(ProfileDialogResult.Saved);
    }

    private async Task DeleteAsync()
    {
        var answer = await new ConfirmDialog("Удалить сервер?",
            $"«{_profile.Name}» пропадёт из списка, вместе с ним — сохранённый пароль и память о прошлой синхронизации. Файлы на сервере и у вас не трогаются.",
            "Удалить", null).ShowDialog<ConfirmResult>(this);
        if (answer == ConfirmResult.Save)
        {
            Close(ProfileDialogResult.Deleted);
        }
    }

    private void ShowProblem(string text, bool isError = true)
    {
        _problem.Text = text;
        if (isError)
        {
            _problem.Foreground = PreviewRow.DeleteBrush;
        }
        else
        {
            _problem.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    private async Task PickFolderAsync(TextBox target)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Локальная папка сайта",
            AllowMultiple = false,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            target.Text = path;
        }
    }

    private async Task PickKeyAsync(TextBox target)
    {
        var start = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Файл закрытого ключа",
            AllowMultiple = false,
            SuggestedStartLocation = Directory.Exists(start) ? await StorageProvider.TryGetFolderFromPathAsync(start) : null,
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            target.Text = path;
        }
    }

    /// <summary>Copies the form into the stored profile (same Id; the list keeps the same object).</summary>
    private static void Copy(SyncProfile from, SyncProfile to)
    {
        to.Name = from.Name;
        to.Protocol = from.Protocol;
        to.Host = from.Host;
        to.Port = from.Port;
        to.User = from.User;
        to.Auth = from.Auth;
        to.KeyFile = from.KeyFile;
        to.RemoteRoot = from.RemoteRoot;
        to.LocalRoot = from.LocalRoot;
        to.Excludes = from.Excludes;
        to.Parallel = from.Parallel;
        to.UploadOnSave = from.UploadOnSave;
    }

    /// <summary>The tabs stay on top, the form scrolls; the result line stays visible under it, next to the buttons.</summary>
    private static Control Layout(StackPanel header, StackPanel body, TextBlock problem)
    {
        var layout = new DockPanel { Width = 460 }; // the most IdeDialog gives its content
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        DockPanel.SetDock(problem, Dock.Bottom);
        layout.Children.Add(problem);
        layout.Children.Add(new ScrollViewer
        {
            Content = body,
            MaxHeight = 640, // fits a 1080p screen at 125 %; the "what to sync" tree is visible without scrolling the form
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 10, 0),
        });
        return layout;
    }

    private static TextBox Input(string placeholder) => new() { Classes = { "sideInput" }, PlaceholderText = placeholder };

    private static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 10, 0, 0) };

    private static TextBlock Hint(string text) => new() { Text = text, Classes = { "caption" }, TextWrapping = TextWrapping.Wrap };

    private static StackPanel Labeled(string label, Control input)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(Label(label));
        panel.Children.Add(input);
        return panel;
    }

    private static Control Column(Control control, int column)
    {
        Grid.SetColumn(control, column);
        return control;
    }

    private static Control WithBrowse(TextBox input, Func<TextBox, Task> pick)
    {
        var row = new DockPanel();
        var browse = new Button { Classes = { "flat" }, Content = "Обзор…", Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += (_, _) => _ = pick(input);
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(input);
        return row;
    }

    private static Control Segments(List<Button> buttons, params (string Text, string Tip, Action Click)[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var (text, tip, click) in items)
        {
            var button = new Button { Classes = { "segment" }, Content = text };
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) => click();
            buttons.Add(button);
            row.Children.Add(button);
        }

        return row;
    }
}
