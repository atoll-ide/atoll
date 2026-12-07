using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Atoll.Core.Plugins;
using Atoll.Core.Settings;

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

        // The saved copy of the catalog, read once; the network is never touched for this.
        if (!_catalogCacheRead)
        {
            _catalogCacheRead = true;
            _catalogIndex ??= Catalog.Cached();
        }

        var catalog = _catalogIndex is { } index && index.Source == CatalogUrl ? index.Plugins : Array.Empty<CatalogEntry>();
        var disabled = _plugins.Plugins
            .Where(p => !p.IsActive && !p.IsBroken)
            .Select(p => new InstalledPlugin(p.Manifest.Id, p.Manifest.Name, p.Manifest.Contributes));
        var installed = _plugins.Plugins.Select(p => p.Manifest.Id).ToHashSet(StringComparer.Ordinal);
        var skip = new HashSet<string>(_settings.DismissedPluginSuggestions, StringComparer.Ordinal);
        skip.UnionWith(_suggestedPlugins);

        if (PluginSuggestions.Find(path, disabled, catalog, installed, skip) is not { } suggestion)
        {
            return;
        }

        _suggestedPlugins.Add(suggestion.PluginId);
        _ = OfferPluginAsync(suggestion, PluginSuggestions.KeyOf(path));
    }

    private async Task OfferPluginAsync(PluginSuggestion suggestion, string fileKey)
    {
        var bannerId = "plugin-suggest:" + suggestion.PluginId;
        int answer;
        if (suggestion.IsInstalled)
        {
            answer = await ShowBanner(bannerId,
                $"Для файлов {fileKey} есть плагин «{suggestion.Name}», но он выключен.",
                new[] { "Включить", "Не сейчас", "Не предлагать" });
        }
        else
        {
            var entry = suggestion.Entry!;
            var from = Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.Host : "папки на диске";
            var size = entry.Size > 0 ? Megabytes(entry.Size) : "архив";
            answer = await ShowBanner(bannerId,
                $"Для файлов {fileKey} есть плагин «{entry.Name}» в каталоге ({size}).",
                new[] { "Установить", "Не сейчас", "Не предлагать" },
                (entry.Description.Length > 0 ? entry.Description + "\n" : "")
                + $"«{entry.Name}» {entry.Version}: скачается {size} с {from}, контрольная сумма будет проверена. "
                + "Удалить можно на странице «Плагины».");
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

                StatusText.Text = $"«{suggestion.Name}» больше не предлагается · включить или установить можно на странице «Плагины»";
                break;
        }
    }
}
