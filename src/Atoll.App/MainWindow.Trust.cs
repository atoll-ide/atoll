using System;
using System.IO;
using Avalonia.Controls;
using Atoll.Core.Settings;
using Atoll.Sdk;
using Atoll.Core.Localization;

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
        Command("trust.folder", L.T("command.trust.folder", "Trust the Open Folder"), null, () => TrustFolder(TrustTarget()), when: () => TrustTarget() is { } f && !_settings.IsTrusted(f));
        Command("trust.revoke", L.T("command.trust.revoke", "Revoke Trust in the Open Folder"), null, RevokeTrust, when: () => _tree.RootPath is { } f && _settings.IsTrusted(f));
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
            L.T("trust.banner", "Restricted mode: the folder “{0}” is opened for the first time. Git, language servers, Run and the AI agent are off until you trust it.", name),
            [L.T("trust.banner.trust", "I Trust This Folder"), L.T("trust.banner.notNow", "Not Now")],
            L.T("trust.details.1", "A folder from elsewhere (a downloaded archive, someone else's repository) can run its own code through them: Git settings,") +
            L.T("trust.details.2", "its own TypeScript, a C# project build, a Python interpreter. Editing, highlighting, search and the terminal work anyway.") +
            L.T("trust.details.3", "Trust applies to “{0}” and all its subfolders; to revoke it — the palette (Ctrl+Shift+P) → “Revoke Trust in the Open Folder”.", folder));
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
        StatusText.Text = L.T("trust.trusted", "You trust the folder “{0}”: Git, servers and Run are on", Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)));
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
        StatusText.Text = L.T("trust.revoked", "Trust in the folder revoked: Git, language servers, Run and the AI agent are off");
        TrustChanged?.Invoke();
    }

    /// <summary>The status bar mark: shown while the open folder (or the active file's folder) is not trusted.</summary>
    private void UpdateTrustIndicator()
    {
        var target = TrustTarget();
        TrustButton.IsVisible = target is not null && !_settings.IsTrusted(target);
        ToolTip.SetTip(TrustButton, L.T("trust.button.tip", "Git, language servers, Run and the AI agent are off until you trust the folder — click to decide"));
    }
}
