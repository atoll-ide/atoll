using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.App.Plugins;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>
/// "Плагины" page: every plugin found next to the IDE with an on/off switch. Turning one on loads
/// it right away; turning it off removes its tabs and commands at once, and its code leaves
/// memory at the next start.
/// </summary>
public sealed class PluginsPage : UserControl
{
    private readonly Func<PluginManager> _manager;
    private readonly Action<PluginInfo, bool> _setEnabled;
    private readonly Func<PluginInfo, Control?>? _details;
    private readonly Action<PluginInfo>? _uninstall;
    private readonly Func<Control>? _catalog;
    private readonly StackPanel _list = new() { Spacing = 8 };

    /// <param name="details">Extra lines under a plugin (e.g. a language plugin's server with an install button), or null.</param>
    /// <param name="installFromFile">"Установить из файла…"; null hides the button.</param>
    /// <param name="uninstall">Removes a plugin the user installed; null hides the buttons.</param>
    public PluginsPage(Func<PluginManager> manager, Action<PluginInfo, bool> setEnabled, Func<PluginInfo, Control?>? details = null,
        Action? installFromFile = null, Action<PluginInfo>? uninstall = null, Func<Control>? catalog = null)
    {
        _manager = manager;
        _setEnabled = setEnabled;
        _details = details;
        _uninstall = uninstall;
        _catalog = catalog;

        var intro = new TextBlock
        {
            Text = L.T("pluginsPage.intro.1", "Git, server sync, language support and the AI chat are separate plugins. ")
                   + L.T("pluginsPage.intro.2", "A disabled plugin is not loaded at startup and takes no memory or time."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        };
        intro.Classes.Add("caption");

        var content = new StackPanel { MaxWidth = 720, Margin = new Thickness(28, 22, 28, 28) };
        content.Children.Add(new TextBlock
        {
            Text = L.T("pluginsPage.title", "Plugins"),
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 6),
        }.WithFontSize(UiFont.Title));
        content.Children.Add(intro);
        if (installFromFile is not null)
        {
            var install = new Button { Content = L.T("pluginsPage.installFromFile", "Install from File…"), Margin = new Thickness(0, 0, 0, 14) };
            ToolTip.SetTip(install, L.T("pluginsPage.installFromFile.tip", "A plugin in a .zip archive (plugin.json at the archive's root). Before installing, the IDE shows what plugin it is."));
            install.Click += (_, _) => installFromFile();
            content.Children.Add(install);
        }

        content.Children.Add(_list);

        Content = new ScrollViewer { Content = content };
    }

    /// <summary>Rebuilds the list from the current state of the plugins.</summary>
    public void Refresh()
    {
        _list.Children.Clear();
        if (_catalog is not null)
        {
            _list.Children.Add(_catalog());
        }

        var manager = _manager();
        if (manager.Plugins.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = L.T("pluginsPage.noPlugins", "No plugins found. The IDE looks for them in {0}", manager.Folder),
                TextWrapping = TextWrapping.Wrap,
            };
            empty.Classes.Add("caption");
            _list.Children.Add(empty);
            return;
        }

        AddGroup(L.T("pluginsPage.group.features", "Installed: IDE features"), null,
            Sorted(manager.Plugins.Where(p => !p.Manifest.IsLanguagePack && !p.Manifest.IsUiLanguagePack)));
        AddGroup(L.T("pluginsPage.group.languages", "Installed: languages"),
            L.T("pluginsPage.languages.hint.1", "Each language is a separate plugin: highlighting, snippets, a language server (completion, errors). ")
            + L.T("pluginsPage.languages.hint.2", "Without the plugin, a file gets the built-in basic highlighting."),
            Sorted(manager.Plugins.Where(p => p.Manifest.IsLanguagePack)));
        AddGroup(L.T("pluginsPage.group.uiLanguages", "Installed: interface languages"),
            L.T("pluginsPage.uiLanguages.hint", "The language is chosen in Settings → Appearance and applies after a restart."),
            Sorted(manager.Plugins.Where(p => p.Manifest.IsUiLanguagePack)));
    }

    // By id, as the folders are read at start: a plugin installed by the user (found first) or just now
    // stays in the same place as the built-in one it replaces.
    private static List<PluginInfo> Sorted(IEnumerable<PluginInfo> plugins) =>
        plugins.OrderBy(p => p.Manifest.Id, StringComparer.OrdinalIgnoreCase).ToList();

    private void AddGroup(string title, string? caption, IReadOnlyList<PluginInfo> plugins)
    {
        if (plugins.Count == 0)
        {
            return;
        }

        _list.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, _list.Children.Count == 0 ? 0 : 14, 0, 0),
        }.WithFontSize(UiFont.Large));
        if (caption is not null)
        {
            var text = new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap };
            text.Classes.Add("caption");
            _list.Children.Add(text);
        }

        foreach (var plugin in plugins)
        {
            _list.Children.Add(BuildRow(plugin));
        }
    }

    private Control BuildRow(PluginInfo plugin)
    {
        var manifest = plugin.Manifest;

        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = manifest.Name, FontWeight = FontWeight.SemiBold }.WithFontSize(UiFont.Large));
        if (manifest.Version.Length > 0)
        {
            var version = new TextBlock { Text = manifest.Version, VerticalAlignment = VerticalAlignment.Bottom };
            version.Classes.Add("caption");
            title.Children.Add(version);
        }

        var info = new StackPanel { Spacing = 4 };
        info.Children.Add(title);
        if (manifest.Description.Length > 0)
        {
            info.Children.Add(new TextBlock { Text = manifest.Description, TextWrapping = TextWrapping.Wrap });
        }

        var state = new TextBlock
        {
            Text = StateText(plugin)
                   + (plugin.WaitingVersion is { } waiting ? L.T("pluginsPage.waiting", " · {0} is installed and starts working after a restart", waiting) : "")
                   + (plugin.IsUserInstalled ? L.T("pluginsPage.userInstalled", " · installed by you") : ""),
            TextWrapping = TextWrapping.Wrap,
        };
        state.Classes.Add("caption");
        info.Children.Add(state);
        if (plugin.IsActive && _details?.Invoke(plugin) is { } details)
        {
            info.Children.Add(details);
        }

        var toggle = new ToggleButton
        {
            Content = plugin.IsActive ? L.T("pluginsPage.on", "Enabled") : L.T("pluginsPage.off", "Disabled"),
            IsChecked = plugin.IsActive,
            MinWidth = 96,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16, 0, 0, 0),
            IsEnabled = !plugin.IsBroken, // plugin.json could not be read: nothing to turn on
        };
        toggle.Classes.Add("chip");
        toggle.IsCheckedChanged += (_, _) => _setEnabled(plugin, toggle.IsChecked == true);

        var buttons = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
        buttons.Children.Add(toggle);
        if (plugin.IsUserInstalled && _uninstall is not null)
        {
            var remove = new Button
            {
                Content = L.T("pluginsPage.remove", "Remove"),
                MinWidth = 96,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(16, 0, 0, 0),
            };
            remove.Classes.Add("small");
            remove.Click += (_, _) => _uninstall(plugin);
            buttons.Children.Add(remove);
        }

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        row.Children.Add(info);
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);

        var card = new Border { Padding = new Thickness(14, 12), Child = row };
        card.Classes.Add("surface");
        return card;
    }

    private static string StateText(PluginInfo plugin)
    {
        if (plugin.Error is { } error)
        {
            return L.T("pluginsPage.error", "Error: {0}", error);
        }

        if (plugin.IsActive && plugin.Instance is Atoll.App.Extensions.ProcessPlugin { Session: { } session })
        {
            return session.State switch
            {
                Atoll.Core.Extensions.ExtensionState.Running => session.ProcessId is { } pid ? L.T("pluginsPage.running.pid", "Running · separate process {0}", pid) : L.T("pluginsPage.running.process", "Running · separate process"),
                Atoll.Core.Extensions.ExtensionState.Starting => L.T("pluginsPage.starting", "Starting…"),
                Atoll.Core.Extensions.ExtensionState.Crashed => L.T("pluginsPage.crashed", "Stopped: error — {0}. It starts again when used", session.Error),
                Atoll.Core.Extensions.ExtensionState.Failed => L.T("pluginsPage.failed", "Not working: {0}", session.Error),
                _ => L.T("pluginsPage.processIdle", "Enabled · the process starts when used"),
            };
        }

        if (plugin.IsActive)
        {
            return L.T("pluginsPage.running", "Running");
        }

        return plugin.NeedsRestartToFreeMemory
            ? L.T("pluginsPage.offNeedsRestart", "Disabled. Memory is freed after the IDE restarts")
            : L.T("pluginsPage.offNotLoaded", "Disabled, not loaded");
    }
}
