using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.App.Plugins;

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
            Text = "Git, синхронизация с сервером, поддержка языков и ИИ-чат — отдельные плагины. "
                   + "Выключенный плагин не загружается при запуске и не тратит память и время.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        };
        intro.Classes.Add("caption");

        var content = new StackPanel { MaxWidth = 720, Margin = new Thickness(28, 22, 28, 28) };
        content.Children.Add(new TextBlock
        {
            Text = "Плагины",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 6),
        });
        content.Children.Add(intro);
        if (installFromFile is not null)
        {
            var install = new Button { Content = "Установить из файла…", Margin = new Thickness(0, 0, 0, 14) };
            ToolTip.SetTip(install, "Плагин в архиве .zip (в корне архива — plugin.json). Перед установкой будет показано, что это за плагин.");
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
                Text = $"Плагины не найдены. IDE ищет их в папке {manager.Folder}",
                TextWrapping = TextWrapping.Wrap,
            };
            empty.Classes.Add("caption");
            _list.Children.Add(empty);
            return;
        }

        AddGroup("Установленные: возможности IDE", null, Sorted(manager.Plugins.Where(p => !p.Manifest.IsLanguagePack)));
        AddGroup("Установленные: языки",
            "Каждый язык — отдельный плагин: подсветка, сниппеты, языковой сервер (автодополнение, ошибки). "
            + "Без плагина файл подсвечивается встроенной базовой подсветкой.",
            Sorted(manager.Plugins.Where(p => p.Manifest.IsLanguagePack)));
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
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, _list.Children.Count == 0 ? 0 : 14, 0, 0),
        });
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
        title.Children.Add(new TextBlock { Text = manifest.Name, FontWeight = FontWeight.SemiBold, FontSize = 14 });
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
            Text = StateText(plugin) + (plugin.IsUserInstalled ? " · установлен вами" : ""),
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
            Content = plugin.IsActive ? "Включён" : "Выключен",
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
                Content = "Удалить",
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
            return $"Ошибка: {error}";
        }

        if (plugin.IsActive && plugin.Instance is Atoll.App.Extensions.ProcessPlugin { Session: { } session })
        {
            return session.State switch
            {
                Atoll.Core.Extensions.ExtensionState.Running => session.ProcessId is { } pid ? $"Работает · отдельный процесс {pid}" : "Работает · отдельный процесс",
                Atoll.Core.Extensions.ExtensionState.Starting => "Запускается…",
                Atoll.Core.Extensions.ExtensionState.Crashed => $"Остановлено: ошибка — {session.Error}. Запустится снова при обращении",
                Atoll.Core.Extensions.ExtensionState.Failed => $"Не работает: {session.Error}",
                _ => "Включено · процесс запустится при обращении",
            };
        }

        if (plugin.IsActive)
        {
            return "Работает";
        }

        return plugin.NeedsRestartToFreeMemory
            ? "Выключен. Память освободится после перезапуска IDE"
            : "Выключен, не загружен";
    }
}
