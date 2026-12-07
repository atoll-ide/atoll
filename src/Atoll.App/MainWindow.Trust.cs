using System;
using System.IO;
using Avalonia.Controls;
using Atoll.Core.Settings;
using Atoll.Sdk;

namespace Atoll.App;

/// <summary>
/// Folder trust (docs/SECURITY.md, S3): a folder from elsewhere must not run its own code just because it
/// was opened. Until the user trusts it, git, language servers, runs and the AI agent stay off; editing,
/// highlighting, search and the terminal work. Asked with a strip above the editor, not a window.
/// </summary>
public partial class MainWindow
{
    private const string TrustBannerId = "folder-trust";

    public event Action? TrustChanged;

    event Action? IIdeHost.TrustChanged
    {
        add => TrustChanged += value;
        remove => TrustChanged -= value;
    }

    bool IIdeHost.IsTrusted(string path) => _settings.IsTrusted(path);

    void IIdeHost.TrustRootFolder() => TrustFolder(TrustTarget());

    private void InitTrust()
    {
        Command("trust.folder", "Доверять открытой папке", null, () => TrustFolder(TrustTarget()), when: () => TrustTarget() is { } f && !_settings.IsTrusted(f));
        Command("trust.revoke", "Отозвать доверие к открытой папке", null, RevokeTrust, when: () => _tree.RootPath is { } f && _settings.IsTrusted(f));
        TrustButton.Click += (_, _) => _ = AskTrustAsync();
        _editorService.ActiveChanged += UpdateTrustIndicator; // without a folder, the active file's folder counts
        UpdateTrustIndicator();
    }

    /// <summary>The open folder, or — without one — the folder of the active file.</summary>
    private string? TrustTarget() =>
        _tree.RootPath ?? (_editorService.Active?.FilePath is { } file ? Path.GetDirectoryName(file) : null);

    /// <summary>A folder was opened: a folder not trusted yet gets the strip.</summary>
    private void OnFolderOpenedForTrust()
    {
        UpdateTrustIndicator();
        if (_tree.RootPath is { } folder && !_settings.IsTrusted(folder))
        {
            _ = AskTrustAsync();
        }
        else
        {
            CloseBanner(TrustBannerId, -1);
        }
    }

    private async System.Threading.Tasks.Task AskTrustAsync()
    {
        if (TrustTarget() is not { } folder || _settings.IsTrusted(folder))
        {
            return;
        }

        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        var answer = await ShowBanner(TrustBannerId,
            $"Ограниченный режим: папка «{name}» открыта впервые. Git, языковые серверы, запуск и ИИ-агент выключены, пока вы ей не доверяете.",
            ["Доверяю этой папке", "Не сейчас"],
            "Чужая папка (скачанный архив, чужой репозиторий) может через них выполнить свой код: настройки Git, " +
            "свой TypeScript, сборку C#-проекта, интерпретатор Python. Правка, подсветка, поиск и терминал работают и так. " +
            $"Доверие действует на «{folder}» и все её подпапки; отозвать — палитра (Ctrl+Shift+P) → «Отозвать доверие к открытой папке».");
        if (answer == 0)
        {
            TrustFolder(folder);
        }
    }

    private void TrustFolder(string? folder)
    {
        if (folder is null || _settings.IsTrusted(folder))
        {
            return;
        }

        _settings.Trust(folder);
        SettingsStore.Save(_settings);
        CloseBanner(TrustBannerId, -1);
        UpdateTrustIndicator();
        StatusText.Text = $"Папке «{Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))}» доверяете: Git, серверы и запуск включены";
        TrustChanged?.Invoke();
    }

    private void RevokeTrust()
    {
        if (_tree.RootPath is not { } folder)
        {
            return;
        }

        _settings.Untrust(folder);
        SettingsStore.Save(_settings);
        UpdateTrustIndicator();
        StatusText.Text = "Доверие к папке отозвано: Git, языковые серверы, запуск и ИИ-агент выключены";
        TrustChanged?.Invoke();
    }

    /// <summary>The status bar mark: shown while the open folder (or the active file's folder) is not trusted.</summary>
    private void UpdateTrustIndicator()
    {
        var target = TrustTarget();
        TrustButton.IsVisible = target is not null && !_settings.IsTrusted(target);
        ToolTip.SetTip(TrustButton, "Git, языковые серверы, запуск и ИИ-агент выключены, пока вы не доверяете папке — нажмите, чтобы решить");
    }
}
