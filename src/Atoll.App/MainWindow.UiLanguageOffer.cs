using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Atoll.Core.Localization;
using Atoll.Core.Plugins;
using Atoll.Core.Settings;

namespace Atoll.App;

/// <summary>
/// Windows speaks a language the IDE is not shown in yet, and the catalog has a pack for it (<c>locale-&lt;language&gt;</c>):
/// a banner offers it, once per session; "Don't Ask" is remembered like other plugin suggestions. Only with the
/// language left on Automatic — a user who chose English keeps it. The saved copy of the catalog is used; the
/// network is not touched for this.
/// </summary>
public partial class MainWindow
{
    private bool _uiLanguageOffered;

    private void OfferUiLanguagePack()
    {
        if (_uiLanguageOffered || L.Language != "en"
            || !(string.IsNullOrEmpty(_settings.Language) || _settings.Language == LanguagePacks.Automatic))
        {
            return;
        }

        var windows = CultureInfo.CurrentUICulture;
        if (windows.TwoLetterISOLanguageName is "en" or "iv")
        {
            return;
        }

        _catalogIndex ??= Catalog.Cached();
        if (_catalogIndex is not { } index || index.Source != CatalogUrl)
        {
            return; // no catalog yet: asked again after it is read (first run)
        }

        var entry = index.Plugins.FirstOrDefault(e => e.Id == "locale-" + windows.Name.ToLowerInvariant())
                    ?? index.Plugins.FirstOrDefault(e => e.Id == "locale-" + windows.TwoLetterISOLanguageName);
        if (entry is null || _plugins.Plugins.Any(p => p.Manifest.Id == entry.Id) || _settings.DismissedPluginSuggestions.Contains(entry.Id))
        {
            return;
        }

        _uiLanguageOffered = true;
        _ = OfferUiLanguagePackAsync(entry, windows);
    }

    private async Task OfferUiLanguagePackAsync(CatalogEntry entry, CultureInfo windows)
    {
        // The pack is not there yet, so the text is English — with the language's own name, which its speaker reads.
        var native = windows.Parent.NativeName.Length > 0 ? windows.Parent.NativeName : windows.NativeName;
        native = native.Length > 0 ? char.ToUpper(native[0], windows) + native[1..] : entry.Name;
        var size = entry.Size > 0 ? Megabytes(entry.Size) : L.T("suggest.archive", "an archive");
        var answer = await ShowBanner("ui-language:" + entry.Id,
            L.T("uiLanguage.offer", "Atoll can speak {0}. Install the language pack ({1})?", native, size),
            new[] { L.T("suggest.install", "Install"), L.T("suggest.notNow", "Not Now"), L.T("uiLanguage.never", "Don't Ask") });
        switch (answer)
        {
            case 0:
                await InstallFromCatalogAsync(entry, askFirst: false);
                if (_plugins.Plugins.Any(p => p.Manifest.Id == entry.Id))
                {
                    StatusText.Text = L.T("uiLanguage.installed", "{0} is installed — restart Atoll to switch the language", native);
                }

                break;
            case 2:
                if (!_settings.DismissedPluginSuggestions.Contains(entry.Id))
                {
                    _settings.DismissedPluginSuggestions.Add(entry.Id);
                    SettingsStore.Save(_settings);
                }

                break;
        }
    }
}
