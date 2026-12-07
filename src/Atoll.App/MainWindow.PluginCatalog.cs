using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Plugins;
using Atoll.Core.Settings;
using Atoll.Sdk;
using Atoll.Sdk.UI;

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
        _catalogProgress = "Загружаю список плагинов…";
        _pluginsPage?.Refresh();
        try
        {
            _catalogIndex = await Catalog.RefreshAsync(url, CancellationToken.None);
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
        var refresh = new Button { Content = "Обновить список", IsEnabled = CatalogUrl is not null && !_catalogBusy };
        refresh.Classes.Add("small");
        refresh.Click += (_, _) => _ = RefreshCatalogAsync();
        var address = new Button { Content = "Адрес каталога…" };
        address.Classes.Add("small");
        ToolTip.SetTip(address, "Откуда брать список плагинов: ссылка на index.json (например, в репозитории GitHub) или папка на диске");
        address.Click += (_, _) => _ = AskCatalogUrlAsync();
        var bundles = new Button { Content = "Наборы…" };
        bundles.Classes.Add("small");
        ToolTip.SetTip(bundles, "«Чем занимаетесь?»: готовые наборы плагинов для веба, PHP, C#, C++, Python, Unity, Unreal");
        bundles.Click += (_, _) => OpenWelcome();
        buttons.Children.Add(bundles);
        buttons.Children.Add(refresh);
        buttons.Children.Add(address);
        header.Children.Add(buttons);
        header.Children.Add(new TextBlock { Text = "Доступные", FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        section.Children.Add(header);

        string? note = null;
        if (CatalogUrl is null)
        {
            note = "Каталог плагинов ещё не подключён. Когда появится репозиторий с плагинами, его адрес будет здесь по умолчанию; "
                   + "пока можно указать свой — «Адрес каталога…» (ссылка на index.json или папка с index.json и архивами).";
        }
        else if (_catalogProgress is not null)
        {
            note = _catalogProgress;
        }
        else if (_catalogError is not null)
        {
            note = $"Список не обновлён: {_catalogError}" + (_catalogIndex?.Source == CatalogUrl ? " Показан прошлый." : "");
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
            var newer = installed is null || PluginCatalog.CompareVersions(entry.Version, installed.Manifest.Version) > 0;
            if (!newer)
            {
                continue;
            }

            offered++;
            section.Children.Add(CatalogRow(entry, installed?.Manifest.Version));
        }

        if (offered == 0)
        {
            section.Children.Add(Caption($"Всё из каталога уже установлено ({index.Plugins.Count} плагинов)."));
        }

        return section;
    }

    private Control CatalogRow(CatalogEntry entry, string? installedVersion)
    {
        var info = new StackPanel { Spacing = 4 };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = entry.Name, FontWeight = FontWeight.SemiBold, FontSize = 14 });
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
            Content = !compatible ? "Нужна новая IDE" : installedVersion is null ? $"Установить{size}" : $"Обновить{size}",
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
        var from = Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.Host : "папки на диске";
        var answer = !askFirst ? ConfirmResult.Save : await new ConfirmDialog(installed is null ? "Установить плагин" : "Обновить плагин",
                (installed is null
                    ? $"Будет скачан и установлен «{entry.Name}» {entry.Version}"
                    : $"«{installed.Manifest.Name}» {installed.Manifest.Version} будет заменён версией {entry.Version}")
                + $".\nСкачается {(entry.Size > 0 ? Megabytes(entry.Size) : "архив")} с {from}; контрольная сумма будет проверена."
                + (installed is { IsUserInstalled: false } ? "\n\nЭто встроенный плагин IDE: скачанный заменит его и будет работать вместо него." : ""),
                installed is null ? "Установить" : "Обновить", null)
            .ShowDialog<ConfirmResult>(this);
        if (answer != ConfirmResult.Save)
        {
            return;
        }

        _catalogBusy = true;
        _catalogProgress = $"Скачиваю «{entry.Name}»…";
        _pluginsPage?.Refresh();
        string? file = null;
        try
        {
            var progress = new Progress<long>(bytes =>
            {
                StatusText.Text = entry.Size > 0
                    ? $"Скачиваю «{entry.Name}»: {bytes * 100 / entry.Size}%"
                    : $"Скачиваю «{entry.Name}»: {Megabytes(bytes)}";
            });
            file = await Catalog.DownloadAsync(entry, Path.Combine(SettingsStore.Folder, "catalog", "downloads"), progress, CancellationToken.None);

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
            StatusText.Text = $"«{entry.Name}» не установлен: {ex.Message}";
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
        var text = await new InputDialog("Адрес каталога плагинов",
                "Ссылка на index.json (https://…) или папка с index.json и архивами. Пусто — каталог проекта по умолчанию.",
                current, "Сохранить") { AllowEmpty = true }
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

    private static string Megabytes(long bytes) => bytes < 1 << 20 ? $"{Math.Max(1, bytes / 1024)} КБ" : $"{bytes / 1024.0 / 1024.0:N1} МБ";

    private static TextBlock Caption(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.Classes.Add("caption");
        return block;
    }
}
