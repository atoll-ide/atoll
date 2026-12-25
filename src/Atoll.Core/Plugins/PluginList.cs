using System;
using System.Collections.Generic;
using System.Linq;

namespace Atoll.Core.Plugins;

/// <summary>The groups of the plugins page, in the order they are shown.</summary>
public enum PluginGroup
{
    Features,
    Languages,
    UiLanguages,
}

public enum PluginListTab
{
    Installed,
    Catalog,
    Updates,
}

public enum PluginListState
{
    All,
    Enabled,
    Disabled,
}

/// <summary>A plugin as the lists of the plugins page need it, installed or only in the catalog.</summary>
public sealed record PluginListItem(string Id, string Name, string Summary, string Description, PluginGroup Group,
    bool IsInstalled, bool IsEnabled, bool HasUpdate);

public sealed record PluginListGroup(PluginGroup Group, IReadOnlyList<PluginListItem> Items);

/// <summary>Which plugins the page lists: by tab, state and the words of the search field.</summary>
public static class PluginList
{
    public static bool IsIn(PluginListItem item, PluginListTab tab) => tab switch
    {
        PluginListTab.Installed => item.IsInstalled,
        PluginListTab.Catalog => !item.IsInstalled,
        _ => item.IsInstalled && item.HasUpdate,
    };

    public static int Count(IEnumerable<PluginListItem> items, PluginListTab tab) => items.Count(i => IsIn(i, tab));

    /// <summary>
    /// The groups that have something to show, each sorted by name. <paramref name="state"/> is for the installed
    /// tab only: what is not installed is neither on nor off, and an update matters in both cases.
    /// </summary>
    public static IReadOnlyList<PluginListGroup> Build(IEnumerable<PluginListItem> items, PluginListTab tab, PluginListState state, string search)
    {
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return items
            .Where(i => IsIn(i, tab))
            .Where(i => tab != PluginListTab.Installed || state == PluginListState.All || i.IsEnabled == (state == PluginListState.Enabled))
            .Where(i => words.All(w => Matches(i, w)))
            .GroupBy(i => i.Group)
            .OrderBy(g => g.Key)
            .Select(g => new PluginListGroup(g.Key, g
                .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(i => i.Id, StringComparer.Ordinal)
                .ToList()))
            .ToList();
    }

    private static bool Matches(PluginListItem item, string word) =>
        new[] { item.Id, item.Name, item.Summary, item.Description }.Any(t => t.Contains(word, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>One line about a plugin: its summary, or the first sentence of the description of one that has none.</summary>
    public static string SummaryOf(string summary, string description)
    {
        if (summary.Trim() is { Length: > 0 } own)
        {
            return OneLine(own);
        }

        var text = OneLine(description.Trim());
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        return end > 0 ? text[..end] : text.TrimEnd('.');
    }

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>
/// The "icon" of plugin.json: up to three characters ("C#"), or a line drawing — SVG path data in a 24×24 box, the
/// same as the icon of a tab.
/// </summary>
public static class PluginIcon
{
    public const int MaxLetters = 3;

    /// <summary>Longer than any sensible drawing: such an icon is not read.</summary>
    public const int MaxPathLength = 4000;

    public static bool IsLetters(string? icon) => icon?.Trim() is { Length: > 0 and <= MaxLetters };

    /// <summary>Looks like path data (starts with a move, only commands and numbers); drawing it can still fail.</summary>
    public static bool IsPath(string? icon) =>
        icon?.Trim() is { Length: > MaxLetters and <= MaxPathLength } path && path[0] is 'M' or 'm'
        && path.All(c => char.IsAsciiDigit(c) || "MmLlHhVvCcSsQqTtAaZzEe+-., \t\r\n".Contains(c));
}
