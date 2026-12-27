using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Atoll.App.Plugins;
using Atoll.Core.Localization;
using Atoll.Core.Settings;

namespace Atoll.App;

/// <summary>
/// What has to be ready before the first control is created: the settings, the list of plugins and the UI
/// language (its translations come from language-pack plugins, and every text of the window is taken from
/// them when it is built). Runs in Program.Main before Avalonia starts; the window takes the results.
/// </summary>
internal static class Startup
{
    private static AppSettings? _settings;
    private static PluginManager? _plugins;

    public static AppSettings Settings
    {
        get
        {
            Run();
            return _settings!;
        }
    }

    public static PluginManager Plugins
    {
        get
        {
            Run();
            return _plugins!;
        }
    }

    /// <summary>Tabs and panels by project.</summary>
    public static ProjectSessions Sessions { get; } = new(Path.Combine(SettingsStore.Folder, "sessions"));

    /// <summary>
    /// The settings with the project this window is for (<see cref="Windows.StartPlan"/>). Its state is in the settings
    /// already when it is the window closed last.
    /// </summary>
    /// <returns>The project, null without one.</returns>
    public static string? RunFor(Atoll.Core.Windows.StartPlan plan)
    {
        _applyPending = plan.IsFirst;
        Run();
        var settings = _settings!;
        if (!plan.AsLastTime && !(plan.Folder is { } folder && settings.LastFolder is { } last && Atoll.Core.Windows.WindowInfo.SamePath(folder, last)))
        {
            var known = Sessions.Load(plan.Folder, settings);
            if (!known && !plan.IsFirst && settings.Window is { Maximized: false } place)
            {
                (place.X, place.Y) = (place.X + 32, place.Y + 32); // not exactly over the other window
            }
        }

        return settings.LastFolder is { } project && Directory.Exists(project) ? project : null;
    }

    private static bool _applyPending = true;
    private static System.Threading.Tasks.Task<AppSettings>? _reading;

    /// <summary>Reads the settings on another thread, while this one finds out which window it is going to be.</summary>
    public static void ReadSettingsAhead() => _reading = System.Threading.Tasks.Task.Run(SettingsStore.Load);

    /// <summary>Time spent reading plugin manifests and translations, ms (shown with the startup time).</summary>
    public static long Milliseconds { get; private set; }

    /// <summary>Reads the settings and plugin manifests and loads the UI language. Only the first call does anything.</summary>
    public static void Run()
    {
        if (_settings is not null)
        {
            return;
        }

        var clock = Stopwatch.StartNew();
        _settings = _reading?.GetAwaiter().GetResult() ?? SettingsStore.Load();
        _plugins = new PluginManager(Path.Combine(AppContext.BaseDirectory, "plugins"), Path.Combine(SettingsStore.Folder, "plugins"));
        _plugins.Discover(_applyPending);

        var packs = EnabledLanguagePacks();
        var language = LanguagePacks.Resolve(_settings.Language, CultureInfo.CurrentUICulture.Name, packs.Select(p => p.Pack.LanguageId));
        L.Use(LanguagePacks.Load(language, packs));
        foreach (var plugin in _plugins.Plugins)
        {
            plugin.Manifest.Localize(L.Current); // the language comes from the manifests, so they are translated after it
        }

        Milliseconds = clock.ElapsedMilliseconds;
    }

    /// <summary>UI languages of the enabled plugins, in plugin order (the user's plugins first).</summary>
    public static List<(string Folder, LocalizationContribution Pack)> EnabledLanguagePacks() =>
        Plugins.Plugins
            .Where(p => !p.IsBroken && !Settings.DisabledPlugins.Contains(p.Manifest.Id))
            .SelectMany(p => (p.Manifest.Contributes?.Localizations ?? []).Select(pack => (p.Folder, pack)))
            .ToList();
}
