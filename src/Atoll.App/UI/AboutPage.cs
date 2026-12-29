using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>
/// Settings → About: the version, updates, "Report a Problem" (a new GitHub issue with the version, Windows and the UI
/// language filled in — no paths, names or files), the logs folder, and links.
/// </summary>
public sealed class AboutPage : UserControl
{
    /// <summary>Made by tools/Site from docs/guide, published with a release (.github/workflows/site.yml).</summary>
    public const string GuideUrl = "https://atoll-ide.github.io/atoll/";

    public AboutPage(string version, string started, Func<bool> checkForUpdates, Action<bool> setCheckForUpdates,
        UpdateRow update, Action<string> openUrl, Action openLogs)
    {
        var form = new StackPanel();

        var names = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = "Atoll IDE", FontWeight = FontWeight.SemiBold });
        names.Children.Add(Details.Caption(L.T("about.version", "Version {0} · preview · MIT license", version)));
        names.Children.Add(Details.Caption(started));
        var product = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        var icon = new Image { Source = new Bitmap(AssetLoader.Open(new Uri("avares://Atoll/Assets/atoll-128.png"))), Width = 48, Height = 48 };
        RenderOptions.SetBitmapInterpolationMode(icon, BitmapInterpolationMode.HighQuality);
        product.Children.Add(icon);
        product.Children.Add(names);
        form.Children.Add(product);

        form.Children.Add(SettingsParts.Group(L.T("about.updates", "UPDATES")));
        form.Children.Add(update);
        form.Children.Add(SettingsParts.Row(L.T("about.updates.auto", "Check for a new version once a day"),
            L.T("about.updates.hint", "Atoll asks GitHub for the list of releases; nothing about you or your files is sent, and nothing is downloaded until you ask."),
            SettingsParts.Toggle(checkForUpdates(), setCheckForUpdates)));

        form.Children.Add(SettingsParts.Group(L.T("about.help", "HELP")));
        form.Children.Add(SettingsParts.Row(L.T("about.guide.title", "Guide"),
            L.T("about.guide.hint", "First steps, languages, shortcuts, common questions. In English."),
            SettingsParts.Button(L.T("about.guide", "Open the Guide"), () => openUrl(GuideUrl))));
        form.Children.Add(SettingsParts.Row(L.T("about.report.title", "Report a problem"),
            L.T("about.report.hint", "Opens a new issue on GitHub with the version and Windows filled in; describe what you did and what happened. A screenshot and the errors.log from the logs folder help."),
            SettingsParts.Button(L.T("about.report", "Create an Issue…"), () => openUrl(IssueUrl(version)))));
        form.Children.Add(SettingsParts.Row(L.T("about.logs.title", "Logs"), L.T("about.logs.hint", "Errors of the IDE; kept on this computer only."),
            SettingsParts.Button(L.T("about.logs", "Open the Folder"), openLogs)));

        form.Children.Add(SettingsParts.Group(L.T("about.links", "ON GITHUB")));
        form.Children.Add(new WrapPanel
        {
            ItemSpacing = 6,
            LineSpacing = 6,
            Margin = new Thickness(0, 5),
            Children =
            {
                SettingsParts.Button(L.T("about.releases", "Releases"), () => openUrl("https://github.com/atoll-ide/atoll/releases")),
                SettingsParts.Button(L.T("about.source", "Source Code"), () => openUrl("https://github.com/atoll-ide/atoll")),
                SettingsParts.Button(L.T("about.catalog", "Plugin Catalog"), () => openUrl("https://github.com/atoll-ide/plugins")),
            },
        });

        Content = SettingsParts.Page(
            SettingsParts.Head(L.T("settings.about", "About"), L.T("about.what", "A fast, light IDE: a small core, everything else as plugins.")), form);
    }

    /// <summary>A new issue with the facts that help: version, Windows, architecture, UI language. Nothing personal.</summary>
    private static string IssueUrl(string version)
    {
        var body = $"**What happened**\n\n\n**What I did before it**\n\n\n---\nAtoll {version} · {Environment.OSVersion.VersionString} · "
                   + $"{System.Runtime.InteropServices.RuntimeInformation.OSArchitecture} · UI: {L.Language}";
        return "https://github.com/atoll-ide/atoll/issues/new?body=" + Uri.EscapeDataString(body);
    }
}
