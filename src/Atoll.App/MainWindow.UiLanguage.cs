using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Atoll.App.UI;
using Atoll.Sdk.UI;
using Atoll.Core.Localization;
using Atoll.Core.Settings;

namespace Atoll.App;

/// <summary>
/// The UI language at the top of Settings → Appearance: Automatic (Windows' language when a pack speaks it),
/// English, and every language of the enabled language-pack plugins. Applied at the next start: every text
/// of the window is taken from the language when the window is built.
/// </summary>
public partial class MainWindow
{
    private Control AppearancePage()
    {
        var form = new StackPanel();
        form.Children.Add(SettingsParts.Group(L.T("appearance.language", "LANGUAGE"), first: true));
        form.Children.Add(BuildLanguageRow());
        form.Children.Add(_themePanel);
        form.Children.Add(SettingsParts.Group(L.T("appearance.rendering", "RENDERING")));
        form.Children.Add(BuildRenderingRow());
        return SettingsParts.Page(
            SettingsParts.Head(L.T("settings.appearance", "Appearance"), L.T("appearance.intro", "The theme changes at once; your own themes are kept next to the built-in ones.")), form);
    }

    /// <summary>A row whose choice needs a restart: the hint says so once another one is chosen.</summary>
    private static Control RestartRow(string title, string hint, string restart, Func<Action<bool>, Control> control)
    {
        var note = Details.Caption(hint);
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        text.Children.Add(note);
        return SettingsParts.Row(text, control(waits =>
        {
            note.Text = waits ? restart : hint;
            note.Classes.Set("accent", waits);
        }), title);
    }

    /// <summary>Graphics card or processor (AppSettings.Rendering), applied at the next start.</summary>
    private Control BuildRenderingRow()
    {
        var started = IsSoftware();
        bool IsSoftware() => string.Equals(_settings.Rendering, "software", StringComparison.OrdinalIgnoreCase);
        return RestartRow(L.T("appearance.rendering.title", "Draw the window with"),
            L.T("appearance.rendering.hint", "The processor needs about 80 MB less memory; on large screens scrolling may be less smooth."),
            L.T("appearance.rendering.restart", "Restart Atoll to switch."),
            waits =>
            {
                void Choose(string? value)
                {
                    _settings.Rendering = value;
                    SettingsStore.Save(_settings);
                    waits(IsSoftware() != started);
                }

                return SettingsParts.Segments(
                [
                    (L.T("appearance.rendering.gpu", "Graphics card"), !started, () => Choose(null)),
                    (L.T("appearance.rendering.software", "Processor"), started, () => Choose("software")),
                ]);
            });
    }

    private Control BuildLanguageRow() => RestartRow(L.T("appearance.language.button", "Interface language"),
        L.T("appearance.language.hint", "More languages: Settings → Plugins, language packs."),
        L.T("appearance.language.restart", "Restart Atoll to switch the language"),
        waits => SettingsParts.Choice(LanguageTitle(_settings.Language), () =>
            new[] { LanguagePacks.Automatic, "en" }
                .Concat(Startup.EnabledLanguagePacks().Select(p => p.Pack.LanguageId).Distinct(StringComparer.OrdinalIgnoreCase))
                .Select(id => (LanguageTitle(id), (Avalonia.Media.FontFamily?)null, (Action)(() =>
                {
                    _settings.Language = id;
                    SettingsStore.Save(_settings);
                    waits(WouldUse(id) != L.Language);
                })))));

    /// <summary>The language a choice resolves to with the packs that are enabled now.</summary>
    private static string WouldUse(string? choice) =>
        LanguagePacks.Resolve(choice, System.Globalization.CultureInfo.CurrentUICulture.Name,
            Startup.EnabledLanguagePacks().Select(p => p.Pack.LanguageId));

    private static string LanguageTitle(string? id)
    {
        if (string.IsNullOrEmpty(id) || id == LanguagePacks.Automatic)
        {
            return L.T("appearance.language.auto", "Automatic ({0})", LanguageTitle(WouldUse(null)));
        }

        if (id.Equals("en", StringComparison.OrdinalIgnoreCase))
        {
            return "English";
        }

        var pack = Startup.EnabledLanguagePacks().Select(p => p.Pack)
            .FirstOrDefault(p => p.LanguageId.Equals(id, StringComparison.OrdinalIgnoreCase));
        return pack?.DisplayName ?? id;
    }

}
