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
using Atoll.Core.Localization;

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
            Title = L.T("install.pick.title", "Install Plugin from File"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(L.T("install.pick.filter", "Plugin (.zip)")) { Patterns = ["*.zip"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path)
        {
            return;
        }

        PackageInfo package;
        try
        {
            package = PluginPackage.Inspect(path, PluginManager.SupportedApi);
        }
        catch (InvalidDataException ex)
        {
            await new MessageDialog(L.T("install.notAPlugin", "This Is Not a Plugin"), $"{Path.GetFileName(path)}: {ex.Message}.").ShowDialog(this);
            return;
        }

        var existing = _plugins.Plugins.FirstOrDefault(p => p.Manifest.Id == package.Id);
        var what = existing is null
            ? L.T("install.new", "The plugin “{0}” {1} will be installed", package.Name, package.Version)
            : L.T("install.replace", "The plugin “{0}” {1} will be replaced with version {2}", existing.Manifest.Name, existing.Manifest.Version, package.Version);
        var code = package.HasCode
            ? L.T("install.hasCode", "\n\nThe plugin contains program code: it will run with your rights. Install plugins only from sources you trust.")
            : package.DeclaredPrograms.Count > 0
                ? L.T("install.declaresPrograms", "\n\nThe plugin has no code of its own, but it declares programs — the IDE will download and run them when you agree:\n•")
                  + string.Join("\n• ", package.DeclaredPrograms) + L.T("install.trustSources", "\nInstall plugins only from sources you trust.")
                : L.T("install.dataOnly", "\n\nThe plugin contains only data (highlighting, snippets, language settings) — no program code and no programs.");
        if (existing is { IsUserInstalled: false })
        {
            code += L.T("install.replacesBuiltIn", "\n\nThis is a built-in plugin of the IDE: the one installed from the file replaces it and works instead of it.");
        }
        var answer = await new ConfirmDialog(L.T("install.title", "Install Plugin"),
                L.T("install.details", "{0}.\nFiles: {1:N0}, {2}, folder: {3}{4}", what, package.FileCount, Megabytes(package.UnpackedBytes), Path.Combine(UserPluginsFolder, package.Id), code),
                L.T("install.button", "Install"), null)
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
            result = PluginPackage.Install(path, UserPluginsFolder, PluginManager.SupportedApi);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            StatusText.Text = L.T("install.failed", "The plugin was not installed: {0}", ex.Message);
            RestoreAfterFailedInstall(existing, wasEnabled);
            return;
        }

        // A plugin whose code is already loaded into the IDE (an in-process one that was turned on) cannot be unloaded:
        // starting the new version next to it gave two copies — two panels, two sets of commands. The new files are in
        // place; they are what the next start loads.
        if (result.NeedsRestart || existing is { CanUnload: false, Instance: not null })
        {
            if (existing is not null)
            {
                existing.WaitingVersion = package.Version; // the page stops offering it and offers a restart instead
            }

            RestoreAfterFailedInstall(existing, wasEnabled); // the old version keeps working until then
            StatusText.Text = L.T("install.afterRestart", "“{0}” {1} installed — it starts working after the IDE restarts (the old version is in use now)", package.Name, package.Version);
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
                ? L.T("install.done", "The plugin “{0}” {1} installed", plugin.Manifest.Name, plugin.Manifest.Version)
                : L.T("install.broken", "The plugin is installed but does not work: {0}", plugin.Error);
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
        WindowLink.TellAll(WindowMessage.Refresh);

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

        var answer = await new ConfirmDialog(L.T("uninstall.title", "Remove Plugin"),
                L.T("uninstall.text", "Remove “{0}” {1}? Its folder will be deleted:\n{2}", plugin.Manifest.Name, plugin.Manifest.Version, plugin.Folder),
                L.T("uninstall.button", "Remove"), null)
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
            StatusText.Text = L.T("uninstall.failed", "Could not remove the plugin: {0}", ex.Message);
            _pluginsPage?.Refresh();
            return;
        }

        _plugins.Remove(plugin);
        if (removedNow && _plugins.AddBuiltIn(plugin.Manifest.Id) is { } builtIn && !_settings.DisabledPlugins.Contains(builtIn.Manifest.Id))
        {
            _plugins.Activate(builtIn, this);
        }

        StatusText.Text = removedNow
            ? L.T("uninstall.done", "The plugin “{0}” removed", plugin.Manifest.Name)
            : L.T("uninstall.atRestart", "The plugin “{0}” is disabled and will be removed at the next start (its code is in memory now)", plugin.Manifest.Name);
        RebuildLanguages();
        WindowLink.TellAll(WindowMessage.Refresh);
        _pluginsPage?.Refresh();
    }
}
