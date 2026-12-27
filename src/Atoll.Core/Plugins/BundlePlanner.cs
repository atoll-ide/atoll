using System;
using System.Collections.Generic;
using System.Linq;

namespace Atoll.Core.Plugins;

/// <summary>What the first-run screen does for the chosen bundles: plugins to turn on, to download, programs to install.</summary>
public sealed record BundlePlan(
    IReadOnlyList<string> Enable,
    IReadOnlyList<CatalogEntry> Download,
    IReadOnlyList<CatalogTool> Tools,
    long DownloadBytes)
{
    public bool IsEmpty => Enable.Count == 0 && Download.Count == 0 && Tools.Count == 0;

    /// <summary>How many plugins the plan turns on or installs.</summary>
    public int PluginCount => Enable.Count + Download.Count;
}

/// <summary>Turns the bundles and programs ticked on the first-run screen into a <see cref="BundlePlan"/>.</summary>
public static class BundlePlanner
{
    /// <param name="installed">Plugins already there, id → enabled.</param>
    /// <param name="tools">Programs ticked by the user (ids); ones not offered by the chosen bundles are ignored.</param>
    /// <param name="toolPresent">The program is already there (the IDE's copy, or a suitable one on the computer).</param>
    /// <param name="platform">"win-x64"… for the program sizes.</param>
    /// <param name="supportedApi">The IDE's plugin API: newer plugins are not downloaded.</param>
    public static BundlePlan Plan(CatalogIndex catalog, IEnumerable<string> bundles, IReadOnlyDictionary<string, bool> installed,
        IEnumerable<string> tools, Func<string, bool> toolPresent, string? platform, ApiRange supportedApi)
    {
        var chosen = catalog.Bundles.Where(b => bundles.Contains(b.Id)).ToList();
        var pluginIds = chosen.SelectMany(b => b.Plugins).Distinct().ToList();

        var enable = new List<string>();
        var download = new List<CatalogEntry>();
        foreach (var id in pluginIds)
        {
            if (installed.TryGetValue(id, out var enabled))
            {
                if (!enabled)
                {
                    enable.Add(id);
                }
            }
            else if (catalog.Plugins.FirstOrDefault(e => e.Id == id) is { } entry && supportedApi.Allows(entry.ApiVersion, entry.RunsInIde))
            {
                download.Add(entry);
            }
        }

        var offered = OfferedTools(catalog, chosen);
        var ticked = tools.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var toolList = offered.Where(t => ticked.Contains(t.Id) && !toolPresent(t.Id)).ToList();

        var bytes = download.Sum(e => e.Size) + toolList.Sum(t => t.SizeFor(platform));
        return new BundlePlan(enable, download, toolList, bytes);
    }

    /// <summary>The programs the bundles offer, in their order, each once (described by the first plugin that has it).</summary>
    public static IReadOnlyList<CatalogTool> OfferedTools(CatalogIndex catalog, IEnumerable<CatalogBundle> bundles)
    {
        var result = new List<CatalogTool>();
        foreach (var bundle in bundles)
        {
            foreach (var id in bundle.Tools)
            {
                if (result.Any(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var tool = catalog.Plugins.Where(e => bundle.Plugins.Contains(e.Id)).SelectMany(e => e.Tools)
                    .FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
                if (tool is not null)
                {
                    result.Add(tool);
                }
            }
        }

        return result;
    }
}
