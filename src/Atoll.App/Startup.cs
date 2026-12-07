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

    /// <summary>Files and folders given on the command line, absolute; opened after the session is restored.</summary>
    public static List<string> PathsToOpen { get; } = new();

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
        _settings = SettingsStore.Load();
        _plugins = new PluginManager(Path.Combine(AppContext.BaseDirectory, "plugins"), Path.Combine(SettingsStore.Folder, "plugins"));
        _plugins.Discover();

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
