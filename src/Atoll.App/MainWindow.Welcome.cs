using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Atoll.Core.Languages;
using Atoll.Core.Plugins;
using Atoll.Core.Settings;
using Atoll.Core.Toolchain;
using Atoll.Sdk;

namespace Atoll.App;

/// <summary>
/// «Чем занимаетесь?»: sets of plugins from the catalog (bundles in index.json), shown once on the first
/// run and later from the palette or the plugins page. The chosen bundles are installed in one go in the
/// background; programs (compilers, SDKs) have their own check boxes, unchecked by default.
/// </summary>
public partial class MainWindow
{
    private const string WelcomeViewKey = "atoll:welcome";

    private readonly HashSet<string> _welcomeBundles = new(StringComparer.Ordinal);
    private readonly HashSet<string> _welcomeTools = new(StringComparer.OrdinalIgnoreCase);
    private ContentControl? _welcomeHost;
    private bool _bundlesInstalling;
    private string? _welcomeProgress;
    private string? _welcomeResult;

    /// <summary>After the window opened: the first run with this profile gets the screen.</summary>
    private void ShowWelcomeIfFirstRun()
    {
        if (!_settings.IsFirstRun)
        {
            return;
        }

        _settings.IsFirstRun = false;
        SettingsStore.Save(_settings); // shown once, whatever the user does with it
        OpenWelcome();
    }

    private void OpenWelcome()
    {
        _welcomeHost ??= new ContentControl();
        if (!_bundlesInstalling)
        {
            _welcomeResult = null;
        }

        ((IIdeHost)this).OpenView(WelcomeViewKey, "Чем занимаетесь?", new ScrollViewer { Content = _welcomeHost });
        _catalogIndex ??= Catalog.Cached();
        RefreshWelcome();
        if (CatalogUrl is { } url && !_catalogBusy &&
            (_catalogIndex is null || _catalogIndex.Source != url || DateTime.UtcNow - _catalogIndex.ReadAtUtc > CatalogMaxAge))
        {
            _ = RefreshCatalogForWelcomeAsync();
        }
    }

    private async Task RefreshCatalogForWelcomeAsync()
    {
        var task = RefreshCatalogAsync();
        RefreshWelcome(); // "Загружаю список…"
        await task;
        RefreshWelcome();
    }

    /// <summary>The catalog read from the current address, or null.</summary>
    private CatalogIndex? WelcomeCatalog => _catalogIndex is { } index && index.Source == CatalogUrl ? index : null;

    private BundlePlan? WelcomePlan() => WelcomeCatalog is { } catalog
        ? BundlePlanner.Plan(catalog, _welcomeBundles, InstalledPluginStates(), _welcomeTools, IsToolInIde, ArchiveServer.PlatformKey(), IdeApi.Version)
        : null;

    private Dictionary<string, bool> InstalledPluginStates() =>
        _plugins.Plugins.Where(p => !p.IsBroken)
            .GroupBy(p => p.Manifest.Id)
            .ToDictionary(g => g.Key, g => g.Any(p => !_settings.DisabledPlugins.Contains(p.Manifest.Id)));

    /// <summary>The IDE already has its own copy (a copy on the computer is found only after its plugin is installed).</summary>
    private bool IsToolInIde(string id) => _toolStore.Installed().Any(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    private void RefreshWelcome()
    {
        if (_welcomeHost is null)
        {
            return;
        }

        var content = new StackPanel { MaxWidth = 900, Margin = new Thickness(28, 22, 28, 28), Spacing = 10, HorizontalAlignment = HorizontalAlignment.Left };
        content.Children.Add(new TextBlock { Text = "Чем занимаетесь?", FontSize = 20, FontWeight = FontWeight.SemiBold });
        content.Children.Add(Caption("Выберите один или несколько наборов — IDE поставит для них плагины: подсветку, подсказки, запуск. "
                                     + "Ничего лишнего не скачивается, всё можно поменять потом в «Настройки» → «Плагины»."));

        var catalog = WelcomeCatalog;
        if (catalog is null || catalog.Bundles.Count == 0)
        {
            content.Children.Add(WelcomeNoCatalog(catalog));
            _welcomeHost.Content = content;
            return;
        }

        var cards = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 10, Margin = new Thickness(0, 6, 0, 0) };
        var installed = InstalledPluginStates();
        foreach (var bundle in catalog.Bundles)
        {
            cards.Children.Add(BundleCard(catalog, bundle, installed));
        }

        content.Children.Add(cards);

        var chosen = catalog.Bundles.Where(b => _welcomeBundles.Contains(b.Id)).ToList();
        var tools = BundlePlanner.OfferedTools(catalog, chosen);
        if (tools.Count > 0)
        {
            content.Children.Add(WelcomeTools(tools));
        }

        content.Children.Add(WelcomeFooter(WelcomePlan()!, catalog));
        _welcomeHost.Content = content;
    }

    /// <summary>No catalog, no list yet, or a catalog without bundles: say so and what can be done.</summary>
    private Control WelcomeNoCatalog(CatalogIndex? catalog)
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(0, 8, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        string text;
        if (CatalogUrl is null)
        {
            text = "Каталог плагинов ещё не подключён, поэтому выбирать пока не из чего. Можно указать свой каталог "
                   + "(ссылка на index.json или папка с index.json и архивами) или закрыть эту вкладку — плагины включаются в «Настройки» → «Плагины».";
            buttons.Children.Add(WelcomeButton("Адрес каталога…", primary: true, async () =>
            {
                await AskCatalogUrlAsync();
                RefreshWelcome();
            }));
        }
        else if (_catalogBusy)
        {
            text = "Загружаю список плагинов…";
        }
        else if (catalog is null)
        {
            text = $"Список плагинов не загружен: {_catalogError ?? "нет ответа"}. Проверьте подключение к интернету.";
            buttons.Children.Add(WelcomeButton("Повторить", primary: true, () => RefreshCatalogForWelcomeAsync()));
        }
        else
        {
            text = "В каталоге нет наборов — плагины можно выбрать по одному в «Настройки» → «Плагины».";
            buttons.Children.Add(WelcomeButton("Открыть «Плагины»", primary: true, () =>
            {
                CloseWelcome();
                OpenPluginsPage();
                return Task.CompletedTask;
            }));
        }

        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        if (!_catalogBusy)
        {
            buttons.Children.Add(WelcomeButton("Закрыть", primary: false, () =>
            {
                CloseWelcome();
                return Task.CompletedTask;
            }));
        }

        panel.Children.Add(buttons);
        return panel;
    }

    private Control BundleCard(CatalogIndex catalog, CatalogBundle bundle, IReadOnlyDictionary<string, bool> installed)
    {
        var entries = bundle.Plugins.Select(id => catalog.Plugins.First(e => e.Id == id)).ToList();
        var missing = entries.Where(e => !installed.ContainsKey(e.Id)).ToList();
        var ready = entries.All(e => installed.TryGetValue(e.Id, out var on) && on);

        var info = new StackPanel { Spacing = 6 };
        info.Children.Add(new TextBlock { Text = bundle.Name, FontSize = 15, FontWeight = FontWeight.SemiBold });
        if (bundle.Description.Length > 0)
        {
            info.Children.Add(new TextBlock { Text = bundle.Description, TextWrapping = TextWrapping.Wrap });
        }

        var what = string.Join(", ", entries.Select(e => e.Name));
        var state = ready ? "уже установлено"
            : missing.Count == 0 ? "установлено, включится"
            : $"скачается {Megabytes(missing.Sum(e => e.Size))}";
        info.Children.Add(Caption($"{what} · {state}"));

        var card = new ToggleButton
        {
            Content = info,
            IsChecked = _welcomeBundles.Contains(bundle.Id),
            IsEnabled = !_bundlesInstalling,
            Width = 270,
        };
        card.Classes.Add("bundle");
        Avalonia.Automation.AutomationProperties.SetName(card, bundle.Name);
        card.IsCheckedChanged += (_, _) =>
        {
            _welcomeResult = null; // a new choice: "Установить" again
            if (card.IsChecked == true)
            {
                _welcomeBundles.Add(bundle.Id);
            }
            else
            {
                _welcomeBundles.Remove(bundle.Id);
            }

            Dispatcher.UIThread.Post(RefreshWelcome); // not while the toggle is still handling its click
        };
        return card;
    }

    private Control WelcomeTools(IReadOnlyList<CatalogTool> tools)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(new TextBlock { Text = "ПРОГРАММЫ", Classes = { "header" } });
        panel.Children.Add(Caption("Ставятся в папку IDE и видны только ей (терминалы, запуск, подсказки), системный PATH не меняется. "
                                   + "Если подходящая программа уже есть на компьютере, IDE возьмёт её и ничего не скачает."));
        var platform = ArchiveServer.PlatformKey();
        foreach (var tool in tools)
        {
            var inIde = IsToolInIde(tool.Id);
            var size = tool.SizeFor(platform);
            var box = new CheckBox
            {
                Content = inIde ? $"{tool.Name} — уже установлена" : size > 0 ? $"{tool.Name} · ≈ {Megabytes(size)}" : tool.Name,
                IsChecked = inIde || _welcomeTools.Contains(tool.Id),
                IsEnabled = !inIde && !_bundlesInstalling,
            };
            box.IsCheckedChanged += (_, _) =>
            {
                if (box.IsChecked == true)
                {
                    _welcomeTools.Add(tool.Id);
                }
                else
                {
                    _welcomeTools.Remove(tool.Id);
                }

                Dispatcher.UIThread.Post(RefreshWelcome);
            };
            panel.Children.Add(box);
        }

        return panel;
    }

    private Control WelcomeFooter(BundlePlan plan, CatalogIndex catalog)
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(0, 12, 0, 0) };
        string summary;
        if (_welcomeProgress is not null)
        {
            summary = _welcomeProgress;
        }
        else if (_welcomeResult is not null)
        {
            summary = _welcomeResult;
        }
        else if (_welcomeBundles.Count == 0)
        {
            summary = "Выберите набор — или пропустите: плагины можно включить и потом.";
        }
        else if (plan.IsEmpty)
        {
            summary = "Всё из выбранного уже установлено и включено.";
        }
        else
        {
            var parts = new List<string>();
            if (plan.PluginCount > 0)
            {
                parts.Add($"плагинов: {plan.PluginCount}");
            }

            if (plan.Tools.Count > 0)
            {
                parts.Add($"программ: {plan.Tools.Count}");
            }

            var from = Uri.TryCreate(catalog.Source, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.Host : "папки на диске";
            summary = $"Будет установлено — {string.Join(", ", parts)}"
                      + (plan.DownloadBytes > 0 ? $", скачается ≈ {Megabytes(plan.DownloadBytes)} с {from}; контрольные суммы проверяются." : ".")
                      + " Языковые серверы выбранных плагинов докачаются сами.";
        }

        panel.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (_welcomeResult is null)
        {
            var install = WelcomeButton("Установить", primary: true, InstallBundlesAsync);
            install.IsEnabled = !plan.IsEmpty && !_bundlesInstalling && !_catalogBusy;
            buttons.Children.Add(install);
        }

        if (!_bundlesInstalling)
        {
            buttons.Children.Add(WelcomeButton(_welcomeResult is null ? "Пропустить" : "Закрыть", primary: _welcomeResult is not null, () =>
            {
                CloseWelcome();
                return Task.CompletedTask;
            }));
        }

        panel.Children.Add(buttons);
        return panel;
    }

    private static Button WelcomeButton(string text, bool primary, Func<Task> run)
    {
        var button = new Button { Content = text, MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
        button.Classes.Add("dialog");
        if (primary)
        {
            button.Classes.Add("primary");
        }

        button.Click += (_, _) => _ = run();
        return button;
    }

    private void CloseWelcome() => ((IIdeHost)this).CloseView(WelcomeViewKey);

    /// <summary>
    /// Turns on the chosen plugins that are already there, downloads the rest one by one, then the ticked
    /// programs (skipped when a suitable copy is on the computer). Strips that offer programs stay away
    /// meanwhile: the screen already asked.
    /// </summary>
    private async Task InstallBundlesAsync()
    {
        if (_bundlesInstalling || WelcomePlan() is not { IsEmpty: false } plan)
        {
            return;
        }

        _bundlesInstalling = true;
        var done = 0;
        var failed = new List<string>();
        var present = new List<string>();
        var steps = plan.Enable.Count + plan.Download.Count + plan.Tools.Count;
        var step = 0;

        void Progress(string text)
        {
            _welcomeProgress = $"{++step} из {steps}: {text}";
            RefreshWelcome();
        }

        try
        {
            foreach (var id in plan.Enable)
            {
                var plugin = _plugins.Plugins.FirstOrDefault(p => p.Manifest.Id == id && !p.IsBroken);
                Progress($"включаю «{plugin?.Manifest.Name ?? id}»…");
                if (plugin is not null)
                {
                    SetPluginEnabled(plugin, true);
                }

                if (plugin is { IsActive: true })
                {
                    done++;
                }
                else
                {
                    failed.Add(plugin?.Manifest.Name ?? id);
                }
            }

            foreach (var entry in plan.Download)
            {
                Progress($"скачиваю «{entry.Name}»{(entry.Size > 0 ? $" ({Megabytes(entry.Size)})" : "")}…");
                await InstallFromCatalogAsync(entry, askFirst: false);
                if (_plugins.Plugins.Any(p => p.Manifest.Id == entry.Id && !p.IsBroken))
                {
                    done++;
                }
                else
                {
                    failed.Add(entry.Name);
                }
            }

            foreach (var tool in plan.Tools)
            {
                Progress($"{tool.Name}…");
                if (_languages.Tools.FirstOrDefault(t => string.Equals(t.Id, tool.Id, StringComparison.OrdinalIgnoreCase)) is not { } definition)
                {
                    failed.Add(tool.Name); // its plugin did not install
                    continue;
                }

                var status = await ToolResolver.ResolveAsync(definition, _toolStore, ToolResolver.SystemLookup());
                if (status.IsUsable)
                {
                    present.Add(definition.Name);
                    continue;
                }

                if (await InstallToolAsync(definition, askFirst: false))
                {
                    done++;
                }
                else
                {
                    failed.Add(definition.Name);
                }
            }
        }
        finally
        {
            _bundlesInstalling = false;
            _welcomeProgress = null;
        }

        var result = $"Готово: установлено и включено — {done}.";
        if (present.Count > 0)
        {
            result += $" Уже есть на компьютере, используется она: {string.Join(", ", present)}.";
        }

        if (failed.Count > 0)
        {
            result += $" Не получилось: {string.Join(", ", failed)} — причина в строке состояния; повторить можно в «Настройки» → «Плагины» и «Инструменты».";
        }

        _welcomeResult = result;
        _welcomeBundles.Clear();
        _welcomeTools.Clear();
        StatusText.Text = result;
        RefreshWelcome();
    }
}
