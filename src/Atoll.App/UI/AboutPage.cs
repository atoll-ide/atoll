using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>
/// Settings → About: the version, links, "Report a Problem" (a new GitHub issue with the version, Windows and the UI
/// language filled in — no paths, names or files), the logs folder, and updates.
/// </summary>
public sealed class AboutPage : StackPanel
{
    public AboutPage(string version, string started, Func<bool> checkForUpdates, Action<bool> setCheckForUpdates,
        Action checkNow, Action<string> openUrl, Action openLogs)
    {
        Spacing = 10;
        Margin = new Thickness(28, 22, 28, 28);
        MaxWidth = 720;
        HorizontalAlignment = HorizontalAlignment.Left;

        Children.Add(new TextBlock { Text = "Atoll IDE", FontWeight = FontWeight.SemiBold }.WithFontSize(UiFont.Title));
        Children.Add(Caption(L.T("about.version", "Version {0} · preview · MIT license", version)));
        Children.Add(Caption(started));
        Children.Add(Caption(L.T("about.what", "A fast, light IDE: a small core, everything else as plugins.")));

        var links = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        links.Children.Add(Button(L.T("about.report", "Report a Problem…"), () => openUrl(IssueUrl(version)), primary: true));
        links.Children.Add(Button(L.T("about.releases", "Releases"), () => openUrl("https://github.com/atoll-ide/atoll/releases")));
        links.Children.Add(Button(L.T("about.source", "Source Code"), () => openUrl("https://github.com/atoll-ide/atoll")));
        links.Children.Add(Button(L.T("about.catalog", "Plugin Catalog"), () => openUrl("https://github.com/atoll-ide/plugins")));
        links.Children.Add(Button(L.T("about.logs", "Open the Logs Folder"), openLogs));
        Children.Add(links);
        Children.Add(Caption(L.T("about.report.hint",
            "“Report a Problem” opens a new issue on GitHub with the version and Windows filled in; describe what you did and what happened. A screenshot and the errors.log from the logs folder help.")));

        Children.Add(new TextBlock { Text = L.T("about.updates", "UPDATES"), Classes = { "header" }, Margin = new Thickness(0, 14, 0, 0) });
        var auto = new CheckBox { Content = L.T("about.updates.auto", "Check for a new version once a day"), IsChecked = checkForUpdates() };
        auto.IsCheckedChanged += (_, _) => setCheckForUpdates(auto.IsChecked == true);
        Children.Add(auto);
        Children.Add(Button(L.T("about.updates.now", "Check Now"), checkNow));
        Children.Add(Caption(L.T("about.updates.hint", "Atoll asks GitHub for the list of releases; nothing about you or your files is sent.")));
    }

    /// <summary>A new issue with the facts that help: version, Windows, architecture, UI language. Nothing personal.</summary>
    private static string IssueUrl(string version)
    {
        var body = $"**What happened**\n\n\n**What I did before it**\n\n\n---\nAtoll {version} · {Environment.OSVersion.VersionString} · "
                   + $"{System.Runtime.InteropServices.RuntimeInformation.OSArchitecture} · UI: {L.Language}";
        return "https://github.com/atoll-ide/atoll/issues/new?body=" + Uri.EscapeDataString(body);
    }

    private static Button Button(string text, Action click, bool primary = false)
    {
        var button = new Button { Content = text };
        if (primary)
        {
            button.Classes.Add("primary");
        }

        button.Click += (_, _) => click();
        return button;
    }

    private static TextBlock Caption(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.Classes.Add("caption");
        return block;
    }
}
