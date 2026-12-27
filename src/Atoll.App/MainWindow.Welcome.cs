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
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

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

        ((IIdeHost)this).OpenView(WelcomeViewKey, L.T("welcome.title", "What do you work on?"), new ScrollViewer { Content = _welcomeHost });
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
        ? BundlePlanner.Plan(catalog, _welcomeBundles, InstalledPluginStates(), _welcomeTools, IsToolInIde, ArchiveServer.PlatformKey(), Plugins.PluginManager.SupportedApi)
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
        content.Children.Add(new TextBlock { Text = L.T("welcome.title", "What do you work on?"), FontWeight = FontWeight.SemiBold }.WithFontSize(UiFont.Display));
        content.Children.Add(Caption(L.T("welcome.intro.1", "Choose one or more bundles — the IDE will install plugins for them: highlighting, code intelligence, running. ")
                                     + L.T("welcome.intro.2", "Nothing extra is downloaded, and everything can be changed later in Settings → Plugins.")));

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
            text = L.T("welcome.noCatalog.1", "The plugin catalog is not connected yet, so there is nothing to choose from. You can set your own catalog")
                   + L.T("welcome.noCatalog.2", "(a link to index.json or a folder with index.json and archives) or close this tab — plugins are enabled in Settings → Plugins.");
            buttons.Children.Add(WelcomeButton(L.T("catalog.address", "Catalog Address…"), primary: true, async () =>
            {
                await AskCatalogUrlAsync();
                RefreshWelcome();
            }));
        }
        else if (_catalogBusy)
        {
            text = L.T("catalog.loading", "Loading the list of plugins…");
        }
        else if (catalog is null)
        {
            text = L.T("welcome.catalogFailed", "The plugin list was not loaded: {0}. Check the internet connection.",
                _catalogError ?? L.T("welcome.noAnswer", "no answer"));
            buttons.Children.Add(WelcomeButton(L.T("welcome.retry", "Retry"), primary: true, () => RefreshCatalogForWelcomeAsync()));
        }
        else
        {
            text = L.T("welcome.noBundles", "The catalog has no bundles — plugins can be chosen one by one in Settings → Plugins.");
            buttons.Children.Add(WelcomeButton(L.T("welcome.openPlugins", "Open Plugins"), primary: true, () =>
            {
                CloseWelcome();
                OpenPluginsPage();
                return Task.CompletedTask;
            }));
        }

        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        if (!_catalogBusy)
        {
            buttons.Children.Add(WelcomeButton(L.T("welcome.close", "Close"), primary: false, () =>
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
        info.Children.Add(new TextBlock { Text = bundle.Name, FontWeight = FontWeight.SemiBold }.WithFontSize(UiFont.Large));
        if (bundle.Description.Length > 0)
        {
            info.Children.Add(new TextBlock { Text = bundle.Description, TextWrapping = TextWrapping.Wrap });
        }

        var what = string.Join(", ", entries.Select(e => e.Name));
        var state = ready ? L.T("welcome.state.installed", "already installed")
            : missing.Count == 0 ? L.T("welcome.state.willEnable", "installed, will be enabled")
            : L.T("welcome.state.download", "{0} to download", Megabytes(missing.Sum(e => e.Size)));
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
        panel.Children.Add(new TextBlock { Text = L.T("welcome.programs", "PROGRAMS"), Classes = { "header" } });
        panel.Children.Add(Caption(L.T("welcome.programs.1", "They go into the IDE's folder and are visible only to it (terminals, runs, code intelligence); the system PATH is not changed. ")
                                   + L.T("welcome.programs.2", "If a suitable program is already on the computer, the IDE uses it and downloads nothing.")));
        var platform = ArchiveServer.PlatformKey();
        foreach (var tool in tools)
        {
            var inIde = IsToolInIde(tool.Id);
            var size = tool.SizeFor(platform);
            var box = new CheckBox
            {
                Content = inIde ? L.T("welcome.program.installed", "{0} — already installed", tool.Name) : size > 0 ? $"{tool.Name} · ≈ {Megabytes(size)}" : tool.Name,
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
            summary = L.T("welcome.summary.choose", "Choose a bundle — or skip: plugins can be enabled later too.");
        }
        else if (plan.IsEmpty)
        {
            summary = L.T("welcome.summary.allThere", "Everything chosen is already installed and enabled.");
        }
        else
        {
            var parts = new List<string>();
            if (plan.PluginCount > 0)
            {
                parts.Add(L.T("welcome.summary.plugins", "plugins: {0}", plan.PluginCount));
            }

            if (plan.Tools.Count > 0)
            {
                parts.Add(L.T("welcome.summary.programs", "programs: {0}", plan.Tools.Count));
            }

            var from = Uri.TryCreate(catalog.Source, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.Host : L.T("catalog.fromDisk", "a folder on disk");
            summary = L.T("welcome.summary.install", "To be installed — {0}", string.Join(", ", parts))
                      + (plan.DownloadBytes > 0 ? L.T("welcome.summary.download", ", ≈ {0} to download from {1}; checksums are verified.", Megabytes(plan.DownloadBytes), from) : ".")
                      + L.T("welcome.summary.servers", " Language servers of the chosen plugins are downloaded on their own.");
        }

        panel.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (_welcomeResult is null)
        {
            var install = WelcomeButton(L.T("welcome.install", "Install"), primary: true, InstallBundlesAsync);
            install.IsEnabled = !plan.IsEmpty && !_bundlesInstalling && !_catalogBusy;
            buttons.Children.Add(install);
        }

        if (!_bundlesInstalling)
        {
            buttons.Children.Add(WelcomeButton(_welcomeResult is null ? L.T("welcome.skip", "Skip") : L.T("welcome.close", "Close"), primary: _welcomeResult is not null, () =>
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
            _welcomeProgress = L.T("welcome.step", "{0} of {1}: {2}", ++step, steps, text);
            RefreshWelcome();
        }

        try
        {
            foreach (var id in plan.Enable)
            {
                var plugin = _plugins.Plugins.FirstOrDefault(p => p.Manifest.Id == id && !p.IsBroken);
                Progress(L.T("welcome.step.enable", "enabling “{0}”…", plugin?.Manifest.Name ?? id));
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
                Progress(L.T("welcome.step.download", "downloading “{0}”{1}…", entry.Name, (entry.Size > 0 ? $" ({Megabytes(entry.Size)})" : "")));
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

        var result = L.T("welcome.done", "Done: installed and enabled — {0}.", done);
        if (present.Count > 0)
        {
            result += L.T("welcome.done.present", " Already on the computer and used from there: {0}.", string.Join(", ", present));
        }

        if (failed.Count > 0)
        {
            result += L.T("welcome.done.failed", " Failed: {0} — the reason is in the status bar; retry in Settings → Plugins and Tools.", string.Join(", ", failed));
        }

        _welcomeResult = result;
        _welcomeBundles.Clear();
        _welcomeTools.Clear();
        StatusText.Text = result;
        RefreshWelcome();
    }
}
