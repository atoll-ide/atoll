using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.App.Plugins;
using Atoll.Core.Plugins;
using Atoll.Core.Settings;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// "Доступные" on the plugins page: the catalog (index.json + .zip packages on GitHub or in any folder),
/// with install and update buttons. Nothing is fetched until the page is opened.
/// </summary>
public partial class MainWindow
{
    /// <summary>Re-read the list when the page opens if the copy is older than this.</summary>
    private static readonly TimeSpan CatalogMaxAge = TimeSpan.FromHours(6);

    private PluginCatalog? _catalog;
    private CatalogIndex? _catalogIndex;
    private string? _catalogError;
    private bool _catalogBusy;
    private string? _catalogProgress;

    private PluginCatalog Catalog => _catalog ??= new PluginCatalog(Path.Combine(SettingsStore.Folder, "catalog"));

    /// <summary>The address of index.json: the settings, else the official catalog.</summary>
    private string? CatalogUrl => string.IsNullOrWhiteSpace(_settings.PluginCatalogUrl) ? DefaultCatalogUrl : _settings.PluginCatalogUrl.Trim();

    /// <summary>The official catalog (github.com/atoll-ide/plugins); signed, see CatalogSignature.</summary>
    private const string? DefaultCatalogUrl = "https://raw.githubusercontent.com/atoll-ide/plugins/main/index.json";

    /// <summary>Called when the plugins page opens: shows the copy at once, refreshes it if it is old.</summary>
    private void OnPluginsPageOpened()
    {
        _catalogIndex ??= Catalog.Cached();
        if (CatalogUrl is { } url && !_catalogBusy &&
            (_catalogIndex is null || _catalogIndex.Source != url || DateTime.UtcNow - _catalogIndex.ReadAtUtc > CatalogMaxAge))
        {
            _ = RefreshCatalogAsync();
        }
    }

    private async Task RefreshCatalogAsync()
    {
        if (CatalogUrl is not { } url || _catalogBusy)
        {
            return;
        }

        _catalogBusy = true;
        _catalogError = null;
        _catalogProgress = L.T("catalog.loading", "Loading the list of plugins…");
        _pluginsPage?.Refresh();
        try
        {
            _catalogIndex = await Catalog.RefreshAsync(url, CancellationToken.None);
            OfferUiLanguagePack(); // on the first run the catalog is read only now
        }
        catch (InvalidDataException ex)
        {
            _catalogError = ex.Message;
        }
        finally
        {
            _catalogBusy = false;
            _catalogProgress = null;
            _pluginsPage?.Refresh();
        }
    }

    /// <summary>The "Доступные" block of the plugins page.</summary>
    private Control BuildCatalogSection()
    {
        var section = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 6) };
        var header = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        DockPanel.SetDock(buttons, Dock.Right);
        var refresh = new Button { Content = L.T("catalog.refresh", "Refresh List"), IsEnabled = CatalogUrl is not null && !_catalogBusy };
        refresh.Classes.Add("small");
        refresh.Click += (_, _) => _ = RefreshCatalogAsync();
        var address = new Button { Content = L.T("catalog.address", "Catalog Address…") };
        address.Classes.Add("small");
        ToolTip.SetTip(address, L.T("catalog.address.tip", "Where to take the plugin list from: a link to index.json (for example, in a GitHub repository) or a folder on disk"));
        address.Click += (_, _) => _ = AskCatalogUrlAsync();
        var bundles = new Button { Content = L.T("catalog.bundles", "Bundles…") };
        bundles.Classes.Add("small");
        ToolTip.SetTip(bundles, L.T("catalog.bundles.tip", "“What do you work on?”: ready plugin bundles for the web, PHP, C#, C++, Python, Unity, Unreal"));
        bundles.Click += (_, _) => OpenWelcome();
        buttons.Children.Add(bundles);
        buttons.Children.Add(refresh);
        buttons.Children.Add(address);
        header.Children.Add(buttons);
        header.Children.Add(new TextBlock { Text = L.T("catalog.available", "Available"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }.WithFontSize(UiFont.Large));
        section.Children.Add(header);
        if (_plugins.Plugins.Where(p => p.WaitingVersion is not null).ToList() is { Count: > 0 } waiting)
        {
            section.Children.Add(RestartCard(waiting));
        }

        string? note = null;
        if (CatalogUrl is null)
        {
            note = L.T("catalog.notConnected.1", "The plugin catalog is not connected yet. When a repository with plugins appears, its address will be here by default;")
                   + L.T("catalog.notConnected.2", "for now you can set your own — “Catalog Address…” (a link to index.json or a folder with index.json and archives).");
        }
        else if (_catalogProgress is not null)
        {
            note = _catalogProgress;
        }
        else if (_catalogError is not null)
        {
            note = L.T("catalog.notRefreshed", "The list was not refreshed: {0}", _catalogError) + (_catalogIndex?.Source == CatalogUrl ? L.T("catalog.showingPrevious", " Showing the previous one.") : "");
        }

        if (note is not null)
        {
            section.Children.Add(Caption(note));
        }

        // Only the list read from the current address: not a copy left from a catalog turned off or replaced.
        if (_catalogIndex is not { } index || index.Source != CatalogUrl)
        {
            return section;
        }

        var offered = 0;
        foreach (var entry in index.Plugins.OrderBy(e => e.IsLanguage).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var installed = _plugins.Plugins.FirstOrDefault(p => p.Manifest.Id == entry.Id && !p.IsBroken);
            var newer = installed is null || PluginCatalog.CompareVersions(entry.Version, installed.WaitingVersion ?? installed.Manifest.Version) > 0;
            if (!newer)
            {
                continue;
            }

            offered++;
            section.Children.Add(CatalogRow(entry, installed?.Manifest.Version));
        }

        if (offered == 0)
        {
            section.Children.Add(Caption(L.T("catalog.allInstalled", "Everything in the catalog is already installed ({0} plugins).", index.Plugins.Count)));
        }

        return section;
    }

    /// <summary>Updates that are installed but whose old code is still loaded: which ones, and a button to restart.</summary>
    private Control RestartCard(IReadOnlyList<PluginInfo> waiting)
    {
        var info = new StackPanel { Spacing = 4 };
        info.Children.Add(new TextBlock { Text = L.T("catalog.waiting", "Updates are installed. Restart Atoll to use them"), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }.WithFontSize(UiFont.Large));
        info.Children.Add(Caption(string.Join("\n", waiting.Select(p => $"{p.Manifest.Name}  {p.Manifest.Version} → {p.WaitingVersion}"))));

        var restart = new Button
        {
            Content = L.T("catalog.restart", "Restart Atoll"),
            MinWidth = 96,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16, 0, 0, 0),
        };
        restart.Classes.Add("chip");
        ToolTip.SetTip(restart, L.T("catalog.restart.tip", "Open files come back; terminals and running programs are closed"));
        restart.Click += (_, _) => RestartIde();

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        row.Children.Add(info);
        Grid.SetColumn(restart, 1);
        row.Children.Add(restart);
        var card = new Border { Padding = new Thickness(14, 12), Child = row };
        card.Classes.Add("surface");
        return card;
    }

    private Control CatalogRow(CatalogEntry entry, string? installedVersion)
    {
        var info = new StackPanel { Spacing = 4 };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = entry.Name, FontWeight = FontWeight.SemiBold }.WithFontSize(UiFont.Large));
        title.Children.Add(Caption(installedVersion is null ? entry.Version : $"{installedVersion} → {entry.Version}"));
        info.Children.Add(title);
        if (entry.Description.Length > 0)
        {
            info.Children.Add(new TextBlock { Text = entry.Description, TextWrapping = TextWrapping.Wrap });
        }

        var compatible = entry.ApiVersion <= IdeApi.Version;
        var size = entry.Size > 0 ? $" · {Megabytes(entry.Size)}" : "";
        var button = new Button
        {
            Content = !compatible ? L.T("catalog.needsNewerIde", "Needs a Newer IDE") : installedVersion is null ? L.T("catalog.install", "Install{0}", size) : L.T("catalog.update", "Update{0}", size),
            IsEnabled = compatible && !_catalogBusy,
            MinWidth = 96,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16, 0, 0, 0),
        };
        button.Classes.Add("chip");
        button.Click += (_, _) => _ = InstallFromCatalogAsync(entry);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        row.Children.Add(info);
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        var card = new Border { Padding = new Thickness(14, 12), Child = row };
        card.Classes.Add("surface");
        return card;
    }

    /// <summary>Asks first (what, how big, from where), downloads with a checksum check, then installs as from a file.</summary>
    /// <param name="askFirst">false when the user already agreed in a strip that said what is downloaded and from where.</param>
    private async Task InstallFromCatalogAsync(CatalogEntry entry, bool askFirst = true)
    {
        if (_catalogBusy)
        {
            return;
        }

        var installed = _plugins.Plugins.FirstOrDefault(p => p.Manifest.Id == entry.Id);
        var from = Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.Host : L.T("catalog.fromDisk", "a folder on disk");
        var answer = !askFirst ? ConfirmResult.Save : await new ConfirmDialog(installed is null ? L.T("catalog.installPlugin.title", "Install Plugin") : L.T("catalog.updatePlugin.title", "Update Plugin"),
                (installed is null
                    ? L.T("catalog.installPlugin.text", "“{0}” {1} will be downloaded and installed", entry.Name, entry.Version)
                    : L.T("catalog.updatePlugin.text", "“{0}” {1} will be replaced with version {2}", installed.Manifest.Name, installed.Manifest.Version, entry.Version))
                + (entry.Size > 0
                ? L.T("catalog.download.size", ".\n{0} will be downloaded from {1}; the checksum will be verified.", Megabytes(entry.Size), from)
                : L.T("catalog.download.archive", ".\nAn archive will be downloaded from {0}; the checksum will be verified.", from))
                + (installed is { IsUserInstalled: false } ? L.T("catalog.replacesBuiltIn", "\n\nThis is a built-in plugin of the IDE: the downloaded one replaces it and works instead of it.") : ""),
                installed is null ? L.T("catalog.installButton", "Install") : L.T("catalog.updateButton", "Update"), null)
            .ShowDialog<ConfirmResult>(this);
        if (answer != ConfirmResult.Save)
        {
            return;
        }

        _catalogBusy = true;
        _catalogProgress = L.T("catalog.downloading", "Downloading “{0}”…", entry.Name);
        _pluginsPage?.Refresh();
        string? file = null;
        try
        {
            var downloading = true;
            var progress = new Progress<long>(bytes =>
            {
                if (!downloading)
                {
                    return; // reports are posted: the last one can come after the install and hide what it said
                }

                StatusText.Text = entry.Size > 0
                    ? L.T("catalog.downloading.percent", "Downloading “{0}”: {1}%", entry.Name, bytes * 100 / entry.Size)
                    : L.T("catalog.downloading.bytes", "Downloading “{0}”: {1}", entry.Name, Megabytes(bytes));
            });
            file = await Catalog.DownloadAsync(entry, Path.Combine(SettingsStore.Folder, "catalog", "downloads"), progress, CancellationToken.None);
            downloading = false;

            var package = PluginPackage.Inspect(file, IdeApi.Version);
            if (PluginCatalog.Mismatch(entry, package) is { } mismatch)
            {
                throw new InvalidDataException(mismatch);
            }

            _catalogBusy = false;
            _catalogProgress = null;
            InstallPackage(file, package);
        }
        catch (InvalidDataException ex)
        {
            StatusText.Text = L.T("catalog.installFailed", "“{0}” was not installed: {1}", entry.Name, ex.Message);
        }
        finally
        {
            _catalogBusy = false;
            _catalogProgress = null;
            if (file is not null)
            {
                try { File.Delete(file); } catch (IOException) { }
            }

            _pluginsPage?.Refresh();
        }
    }

    private async Task AskCatalogUrlAsync()
    {
        var current = _settings.PluginCatalogUrl ?? DefaultCatalogUrl ?? "";
        var text = await new InputDialog(L.T("catalog.address.title", "Plugin Catalog Address"),
                L.T("catalog.address.prompt", "A link to index.json (https://…) or a folder with index.json and archives. Empty — the project's default catalog."),
                current, L.T("catalog.address.save", "Save")) { AllowEmpty = true }
            .ShowDialog<string?>(this);
        if (text is null)
        {
            return;
        }

        var value = text.Trim();
        if (Directory.Exists(value))
        {
            value = Path.Combine(value, "index.json");
        }

        _settings.PluginCatalogUrl = value.Length == 0 ? null : value;
        SettingsStore.Save(_settings);
        _catalogIndex = null;
        _catalogError = null;
        await RefreshCatalogAsync();
        _pluginsPage?.Refresh();
    }

    private static string Megabytes(long bytes) => bytes < 1 << 20 ? L.T("size.kb", "{0} KB", Math.Max(1, bytes / 1024)) : L.T("size.mb", "{0:N1} MB", bytes / 1024.0 / 1024.0);

    private static TextBlock Caption(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.Classes.Add("caption");
        return block;
    }
}
