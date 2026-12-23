using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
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
    private Control AppearanceContent()
    {
        var page = new StackPanel { Spacing = 0 };
        page.Children.Add(new TextBlock { Text = L.T("settings.appearance", "Appearance"), FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 14) }
            .WithFontSize(Atoll.Sdk.UI.UiFont.Title));
        page.Children.Add(BuildLanguageRow());
        page.Children.Add(_themePanel);
        page.Children.Add(BuildRenderingRow());
        return page;
    }

    /// <summary>Graphics card or processor (AppSettings.Rendering), applied at the next start.</summary>
    private Control BuildRenderingRow()
    {
        var block = new StackPanel { Spacing = 6, Margin = new Thickness(0, 22, 0, 0) };
        block.Children.Add(new TextBlock { Text = L.T("appearance.rendering", "RENDERING"), Classes = { "header" } });
        var note = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        note.Classes.Add("caption");
        var gpu = new RadioButton { GroupName = "rendering", Content = L.T("appearance.rendering.gpu", "Graphics card") };
        var software = new RadioButton { GroupName = "rendering", Content = L.T("appearance.rendering.software", "Processor — about 80 MB less memory; on large screens scrolling may be less smooth") };
        var current = string.Equals(_settings.Rendering, "software", StringComparison.OrdinalIgnoreCase);
        gpu.IsChecked = !current;
        software.IsChecked = current;
        void Choose(string? value)
        {
            _settings.Rendering = value;
            SettingsStore.Save(_settings);
            note.Text = L.T("appearance.rendering.restart", "Restart Atoll to switch.");
        }

        gpu.IsCheckedChanged += (_, _) => { if (gpu.IsChecked == true) Choose(null); };
        software.IsCheckedChanged += (_, _) => { if (software.IsChecked == true) Choose("software"); };
        block.Children.Add(gpu);
        block.Children.Add(software);
        block.Children.Add(note);
        return block;
    }

    private Control BuildLanguageRow()
    {
        var block = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 18) };
        block.Children.Add(new TextBlock { Text = L.T("appearance.language", "LANGUAGE"), Classes = { "header" } });

        var row = new WrapPanel { ItemSpacing = 10, LineSpacing = 6 };
        var button = new Button { Content = LanguageTitle(_settings.Language), MinWidth = 200, HorizontalContentAlignment = HorizontalAlignment.Left };
        AutomationPropertiesName(button, L.T("appearance.language.button", "Interface language"));
        var note = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        note.Classes.Add("caption");
        row.Children.Add(button);
        row.Children.Add(note);
        block.Children.Add(row);

        var hint = new TextBlock
        {
            Text = L.T("appearance.language.hint", "More languages: Settings → Plugins, language packs."),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        hint.Classes.Add("caption");
        block.Children.Add(hint);

        button.Click += (_, _) =>
        {
            var menu = new MenuFlyout();
            void Add(string? id)
            {
                var item = new MenuItem { Header = LanguageTitle(id) };
                item.Click += (_, _) =>
                {
                    _settings.Language = id;
                    SettingsStore.Save(_settings);
                    button.Content = LanguageTitle(id);
                    note.Text = WouldUse(id) == L.Language
                        ? ""
                        : L.T("appearance.language.restart", "Restart Atoll to switch the language");
                };
                menu.Items.Add(item);
            }

            Add(LanguagePacks.Automatic);
            Add("en");
            foreach (var language in Startup.EnabledLanguagePacks().Select(p => p.Pack.LanguageId)
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Add(language);
            }

            menu.ShowAt(button);
        };
        return block;
    }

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

    private static void AutomationPropertiesName(Control control, string name) =>
        Avalonia.Automation.AutomationProperties.SetName(control, name);
}
