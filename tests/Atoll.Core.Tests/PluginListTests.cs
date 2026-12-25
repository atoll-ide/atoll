using Atoll.Core.Plugins;

namespace Atoll.Core.Tests;

/// <summary>What the plugins page lists, the one-line summaries and the icons of plugin.json.</summary>
public sealed class PluginListTests
{
    private static readonly PluginListItem[] Items =
    [
        new("lang-php", "PHP", "Intelephense", "Hover hints, Xdebug", PluginGroup.Languages, true, true, true),
        new("lang-csharp", "C#", "Roslyn", "Hover hints", PluginGroup.Languages, true, false, false),
        new("git", "Git", "Changes and commits", "Branches", PluginGroup.Features, true, true, false),
        new("locale-ru", "Russian", "The IDE in Russian", "", PluginGroup.UiLanguages, false, false, false),
        new("sftp", "Server Sync", "SFTP or FTPS", "Uploads", PluginGroup.Features, false, false, false),
        new("agents", "AI Agents", "Codex", "", PluginGroup.Features, true, false, true),
    ];

    private static string Show(PluginListTab tab, PluginListState state = PluginListState.All, string search = "") =>
        string.Join("; ", PluginList.Build(Items, tab, state, search).Select(g => $"{g.Group}: {string.Join(", ", g.Items.Select(i => i.Id))}"));

    [Theory]
    [InlineData(PluginListTab.Installed, "Features: agents, git; Languages: lang-csharp, lang-php", 4)]
    [InlineData(PluginListTab.Catalog, "Features: sftp; UiLanguages: locale-ru", 2)]
    [InlineData(PluginListTab.Updates, "Features: agents; Languages: lang-php", 2)]
    public void A_tab_shows_its_plugins_by_group_and_name(PluginListTab tab, string expected, int count)
    {
        Assert.Equal(expected, Show(tab));
        Assert.Equal(count, PluginList.Count(Items, tab));
    }

    [Fact]
    public void The_state_narrows_the_installed_ones_only()
    {
        Assert.Equal("Features: git; Languages: lang-php", Show(PluginListTab.Installed, PluginListState.Enabled));
        Assert.Equal("Features: agents; Languages: lang-csharp", Show(PluginListTab.Installed, PluginListState.Disabled));
        Assert.Equal(Show(PluginListTab.Catalog), Show(PluginListTab.Catalog, PluginListState.Enabled));
        Assert.Equal(Show(PluginListTab.Updates), Show(PluginListTab.Updates, PluginListState.Enabled));
    }

    [Theory]
    [InlineData("xdebug", "Languages: lang-php")] // the description
    [InlineData("  roslyn ", "Languages: lang-csharp")] // the summary
    [InlineData("hover php", "Languages: lang-php")] // every word, in any place
    [InlineData("hover git", "")]
    [InlineData("sftp", "")] // not on this tab
    public void Search_looks_for_every_word(string search, string expected) =>
        Assert.Equal(expected, Show(PluginListTab.Installed, search: search));

    [Theory]
    [InlineData("Short", "Long. Text", "Short")]
    [InlineData("", "The first sentence. The second one.", "The first sentence")]
    [InlineData(" ", "Only one\n line.", "Only one line")]
    [InlineData("", "For .NET 10.0 and later", "For .NET 10.0 and later")]
    [InlineData("", "", "")]
    public void Without_a_summary_the_first_sentence_is_shown(string summary, string description, string expected) =>
        Assert.Equal(expected, PluginList.SummaryOf(summary, description));

    [Theory]
    [InlineData("C#", true, false)]
    [InlineData("</>", true, false)]
    [InlineData("M 4 6.5 L 20 6.5", false, true)]
    [InlineData("PHP8", false, false)]
    [InlineData("icons/logo.svg", false, false)]
    [InlineData("M 0 0 <script>", false, false)]
    [InlineData("  ", false, false)]
    [InlineData(null, false, false)]
    public void An_icon_is_letters_or_a_drawing(string? icon, bool letters, bool path)
    {
        Assert.Equal(letters, PluginIcon.IsLetters(icon));
        Assert.Equal(path, PluginIcon.IsPath(icon));
    }

    [Fact]
    public void A_giant_drawing_is_not_read() => Assert.False(PluginIcon.IsPath("M 0 0" + new string('0', PluginIcon.MaxPathLength)));

    [Fact]
    public void The_catalog_has_summaries_icons_and_changes_and_older_ones_work_without()
    {
        var sha = new string('a', 64);
        var json = $$"""
            { "plugins": [
              { "id": "sftp", "url": "a.zip", "sha256": "{{sha}}", "version": "1.3.0", "summary": "Sync", "icon": "M 1 1 L 2 2", "changes": "Safer" },
              { "id": "locale-xx", "url": "b.zip", "sha256": "{{sha}}", "kind": "locale" },
              { "id": "old", "url": "c.zip", "sha256": "{{sha}}", "description": "An old one", "summary": 5 }
            ] }
            """;

        var entries = PluginCatalog.Parse(json, "https://example.com/index.json");

        Assert.Equal(("Sync", "M 1 1 L 2 2", "Safer", false), (entries[0].Summary, entries[0].Icon, entries[0].Changes, entries[0].IsUiLanguage));
        Assert.True(entries[1].IsUiLanguage);
        Assert.Equal(("", "", ""), (entries[2].Summary, entries[2].Icon, entries[2].Changes));
    }
}
