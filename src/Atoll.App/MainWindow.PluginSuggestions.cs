using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Atoll.Core.Plugins;
using Atoll.Core.Settings;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Offers a plugin when a file no enabled plugin understands is opened: turn on one that is installed
/// but off, or install one from the catalog. A strip above the editor, never a window; at most once
/// per plugin and session, and "Не предлагать" is remembered.
/// </summary>
public partial class MainWindow
{
    private readonly HashSet<string> _suggestedPlugins = new(StringComparer.Ordinal);
    private bool _catalogCacheRead;

    private void SuggestPluginFor(string path)
    {
        if (_languages.FindByPath(path) is not null)
        {
            return; // an enabled plugin already handles it
        }

        var (disabled, catalog, installed) = SuggestionSources();
        var skip = new HashSet<string>(_settings.DismissedPluginSuggestions, StringComparer.Ordinal);
        skip.UnionWith(_suggestedPlugins);

        if (PluginSuggestions.Find(path, disabled, catalog, installed, skip) is not { } suggestion)
        {
            return;
        }

        _suggestedPlugins.Add(suggestion.PluginId);
        _ = OfferPluginAsync(suggestion, PluginSuggestions.KeyOf(path));
    }

    /// <summary>What can be offered: installed plugins that are off, the saved copy of the catalog, and what is installed.</summary>
    private (IEnumerable<InstalledPlugin> Disabled, IReadOnlyList<CatalogEntry> Catalog, HashSet<string> Installed) SuggestionSources()
    {
        // The saved copy of the catalog, read once; the network is never touched for this.
        if (!_catalogCacheRead)
        {
            _catalogCacheRead = true;
            _catalogIndex ??= Catalog.Cached();
        }

        return (_plugins.Plugins
                .Where(p => !p.IsActive && !p.IsBroken)
                .Select(p => new InstalledPlugin(p.Manifest.Id, p.Manifest.Name, p.Manifest.Contributes)),
            _catalogIndex is { } index && index.Source == CatalogUrl ? index.Plugins : Array.Empty<CatalogEntry>(),
            _plugins.Plugins.Select(p => p.Manifest.Id).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>F5 on a file without a debugger: offers the plugin that has one. False: there is none to offer.</summary>
    private bool OfferDebuggerFor(string path, string languageId)
    {
        var (disabled, catalog, installed) = SuggestionSources();
        if (PluginSuggestions.FindDebugger(languageId, disabled, catalog, installed) is not { } suggestion)
        {
            return false;
        }

        StatusText.Text = L.T("debug.notStarted.check", "Debugging not started — the reason is above the editor");
        _ = OfferPluginAsync(suggestion, PluginSuggestions.KeyOf(path), forDebugging: true);
        return true;
    }

    private async Task OfferPluginAsync(PluginSuggestion suggestion, string fileKey, bool forDebugging = false)
    {
        var bannerId = "plugin-suggest:" + suggestion.PluginId;
        int answer;
        if (suggestion.IsInstalled)
        {
            answer = await ShowBanner(bannerId,
                forDebugging
                    ? L.T("suggest.debug.disabled", "{0} files are debugged by the plugin “{1}”, but it is disabled.", fileKey, suggestion.Name)
                    : L.T("suggest.disabled", "For {0} files there is a plugin “{1}”, but it is disabled.", fileKey, suggestion.Name),
                new[] { L.T("suggest.enable", "Enable"), L.T("suggest.notNow", "Not Now"), L.T("suggest.never", "Don't Suggest") }, fileKey: fileKey);
        }
        else
        {
            var entry = suggestion.Entry!;
            var from = Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.Host : L.T("catalog.fromDisk", "a folder on disk");
            var size = entry.Size > 0 ? Megabytes(entry.Size) : L.T("suggest.archive", "an archive");
            answer = await ShowBanner(bannerId,
                forDebugging
                    ? L.T("suggest.debug.inCatalog", "{0} files are debugged by the plugin “{1}” from the catalog ({2}).", fileKey, entry.Name, size)
                    : L.T("suggest.inCatalog", "For {0} files there is a plugin “{1}” in the catalog ({2}).", fileKey, entry.Name, size),
                new[] { L.T("suggest.install", "Install"), L.T("suggest.notNow", "Not Now"), L.T("suggest.never", "Don't Suggest") },
                (entry.Description.Length > 0 ? entry.Description + "\n" : "")
                + L.T("suggest.details.1", "“{0}” {1}: {2} will be downloaded from {3}; the checksum will be verified.", entry.Name, entry.Version, size, from)
                + L.T("suggest.details.2", "It can be removed on the Plugins page."), fileKey);
        }

        switch (answer)
        {
            case 0 when suggestion.IsInstalled:
                if (_plugins.Plugins.FirstOrDefault(p => p.Manifest.Id == suggestion.PluginId) is { } plugin)
                {
                    SetPluginEnabled(plugin, true);
                }

                break;
            case 0:
                await InstallFromCatalogAsync(suggestion.Entry!, askFirst: false);
                break;
            case 2:
                if (!_settings.DismissedPluginSuggestions.Contains(suggestion.PluginId))
                {
                    _settings.DismissedPluginSuggestions.Add(suggestion.PluginId);
                    SettingsStore.Save(_settings);
                }

                StatusText.Text = L.T("suggest.dismissed", "“{0}” is no longer suggested · it can be enabled or installed on the Plugins page", suggestion.Name);
                break;
        }
    }
}
