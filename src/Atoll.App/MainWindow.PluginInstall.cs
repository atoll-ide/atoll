using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Atoll.App.Plugins;
using Atoll.Core.Plugins;
using Atoll.Core.Settings;
using Atoll.Sdk;
using Atoll.Sdk.UI;

namespace Atoll.App;

/// <summary>Installing plugins from a .zip and removing installed ones (the "Плагины" page).</summary>
public partial class MainWindow
{
    private static string UserPluginsFolder => Path.Combine(SettingsStore.Folder, "plugins");

    /// <summary>Picks a .zip, shows what it is and installs it after the user agrees.</summary>
    private async Task InstallPluginFromFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Установить плагин из файла",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Плагин (.zip)") { Patterns = ["*.zip"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path)
        {
            return;
        }

        PackageInfo package;
        try
        {
            package = PluginPackage.Inspect(path, IdeApi.Version);
        }
        catch (InvalidDataException ex)
        {
            await new MessageDialog("Это не плагин", $"{Path.GetFileName(path)}: {ex.Message}.").ShowDialog(this);
            return;
        }

        var existing = _plugins.Plugins.FirstOrDefault(p => p.Manifest.Id == package.Id);
        var what = existing is null
            ? $"Будет установлен плагин «{package.Name}» {package.Version}"
            : $"Плагин «{existing.Manifest.Name}» {existing.Manifest.Version} будет заменён версией {package.Version}";
        var code = package.HasCode
            ? "\n\nВ плагине есть программный код: он будет работать с вашими правами. Ставьте плагины только из источников, которым доверяете."
            : package.DeclaredPrograms.Count > 0
                ? "\n\nСвоего кода в плагине нет, но он объявляет программы — IDE скачает и запустит их, когда вы согласитесь:\n• "
                  + string.Join("\n• ", package.DeclaredPrograms) + "\nСтавьте плагины только из источников, которым доверяете."
                : "\n\nПлагин содержит только данные (подсветка, сниппеты, настройки языка) — без программного кода и программ.";
        if (existing is { IsUserInstalled: false })
        {
            code += "\n\nЭто встроенный плагин IDE: установленный из файла заменит его и будет работать вместо него.";
        }
        var answer = await new ConfirmDialog("Установить плагин",
                $"{what}.\nФайлов: {package.FileCount:N0}, {Megabytes(package.UnpackedBytes)}, папка: {Path.Combine(UserPluginsFolder, package.Id)}{code}",
                "Установить", null)
            .ShowDialog<ConfirmResult>(this);
        if (answer != ConfirmResult.Save)
        {
            return;
        }

        InstallPackage(path, package);
    }

    /// <summary>Installs a checked package the user agreed to, and turns it on where it can be done without a restart.</summary>
    private void InstallPackage(string path, PackageInfo package)
    {
        var existing = _plugins.Plugins.FirstOrDefault(p => p.Manifest.Id == package.Id);

        // A plugin with only data or a separate process can be swapped right away: turn the old one off
        // (an extension's process ends) and forget it first.
        var wasEnabled = existing is null || !_settings.DisabledPlugins.Contains(package.Id);
        if (existing is { CanUnload: true })
        {
            _plugins.Deactivate(existing);
            _plugins.Remove(existing);
        }

        InstallResult result;
        try
        {
            result = PluginPackage.Install(path, UserPluginsFolder, IdeApi.Version);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Плагин не установлен: {ex.Message}";
            RestoreAfterFailedInstall(existing, wasEnabled);
            return;
        }

        if (result.NeedsRestart)
        {
            RestoreAfterFailedInstall(existing, wasEnabled); // the old version keeps working until then
            StatusText.Text = $"«{package.Name}» {package.Version} установлен — заработает после перезапуска IDE (старая версия сейчас занята)";
            return;
        }

        if (existing is not null && _plugins.Plugins.Contains(existing))
        {
            _plugins.Remove(existing); // a built-in one: the installed copy takes its place
        }

        var added = _plugins.AddFolder(result.Folder, user: true);
        if (added is { } plugin)
        {
            if (wasEnabled && plugin.Error is null)
            {
                _plugins.Activate(plugin, this);
            }

            StatusText.Text = plugin.Error is null
                ? $"Плагин «{plugin.Manifest.Name}» {plugin.Manifest.Version} установлен"
                : $"Плагин установлен, но не работает: {plugin.Error}";
        }

        RebuildLanguages();
        // Installing the plugin was the consent to its language servers too: no second question.
        if (added is { IsActive: true } active && _languageHost is { } host)
        {
            _ = host.InstallMissingOfAsync(active.Manifest.Id);
        }

        if (added is { IsActive: true } withTools)
        {
            _ = OfferMissingToolsAsync(withTools.Manifest.Id);
        }

        ToolsChanged?.Invoke();

        _pluginsPage?.Refresh();
    }

    private void RestoreAfterFailedInstall(PluginInfo? existing, bool wasEnabled)
    {
        if (existing is not null && !_plugins.Plugins.Contains(existing) && _plugins.AddFolder(existing.Folder, existing.IsUserInstalled) is { } back && wasEnabled)
        {
            _plugins.Activate(back, this);
            RebuildLanguages();
        }

        _pluginsPage?.Refresh();
    }

    /// <summary>Removes a plugin the user installed; a built-in one with the same id comes back.</summary>
    private async Task UninstallPluginAsync(PluginInfo plugin)
    {
        if (!plugin.IsUserInstalled)
        {
            return;
        }

        var answer = await new ConfirmDialog("Удалить плагин",
                $"Удалить «{plugin.Manifest.Name}» {plugin.Manifest.Version}? Его папка будет удалена:\n{plugin.Folder}",
                "Удалить", null)
            .ShowDialog<ConfirmResult>(this);
        if (answer != ConfirmResult.Save)
        {
            return;
        }

        _plugins.Deactivate(plugin);
        bool removedNow;
        try
        {
            removedNow = PluginPackage.Uninstall(plugin.Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Не удалось удалить плагин: {ex.Message}";
            _pluginsPage?.Refresh();
            return;
        }

        _plugins.Remove(plugin);
        if (removedNow && _plugins.AddBuiltIn(plugin.Manifest.Id) is { } builtIn && !_settings.DisabledPlugins.Contains(builtIn.Manifest.Id))
        {
            _plugins.Activate(builtIn, this);
        }

        StatusText.Text = removedNow
            ? $"Плагин «{plugin.Manifest.Name}» удалён"
            : $"Плагин «{plugin.Manifest.Name}» выключен и будет удалён при следующем запуске (его код сейчас в памяти)";
        RebuildLanguages();
        _pluginsPage?.Refresh();
    }
}
