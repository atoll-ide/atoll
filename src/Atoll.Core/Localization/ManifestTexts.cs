using System.Linq;
using Atoll.Core.Languages;

namespace Atoll.Core.Localization;

/// <summary>
/// Texts of plugin.json (written in English) in the UI language. A language pack translates them by keys built
/// from the manifest, so a plugin does not need keys of its own:
/// <c>plugin.&lt;id&gt;.name</c>, <c>plugin.&lt;id&gt;.summary</c>, <c>plugin.&lt;id&gt;.description</c>, <c>plugin.&lt;id&gt;.changes.&lt;version&gt;</c>, <c>plugin.&lt;id&gt;.screenshot.&lt;name&gt;</c>, <c>plugin.&lt;id&gt;.tool.&lt;tool&gt;.name|description|notice</c>,
/// <c>plugin.&lt;id&gt;.server.&lt;server&gt;.name|notice</c>, <c>plugin.&lt;id&gt;.runner.&lt;language&gt;.name</c>,
/// <c>plugin.&lt;id&gt;.debugger.&lt;type&gt;.check.&lt;check&gt;.message</c>,
/// <c>plugin.&lt;id&gt;.command.&lt;command&gt;</c>, <c>plugin.&lt;id&gt;.view.&lt;view&gt;</c> and <c>….toolTip</c>;
/// bundles of the first-run screen: <c>bundle.&lt;id&gt;.name|description</c>.
/// </summary>
public static class ManifestTexts
{
    public static string PluginName(string id) => $"plugin.{id}.name";

    public static string PluginDescription(string id) => $"plugin.{id}.description";

    public static string PluginSummary(string id) => $"plugin.{id}.summary";

    /// <summary>With the version: a language pack made for another version must not describe this one.</summary>
    public static string PluginChanges(string id, string version) => $"plugin.{id}.changes.{version}";

    /// <param name="name">The picture's file name without the extension.</param>
    public static string Screenshot(string plugin, string name) => $"plugin.{plugin}.screenshot.{name}";

    public static string ToolName(string plugin, string tool) => $"plugin.{plugin}.tool.{tool}.name";

    public static string DebugCheckMessage(string plugin, string debugger, string check) => $"plugin.{plugin}.debugger.{debugger}.check.{check}.message";

    public static string DebugFilterLabel(string plugin, string debugger, string filter) => $"plugin.{plugin}.debugger.{debugger}.exceptionFilter.{filter}";

    public static string ServerAnswerMessage(string plugin, string server, string method) => $"plugin.{plugin}.server.{server}.answer.{method}";

    public static string BundleName(string id) => $"bundle.{id}.name";

    public static string BundleDescription(string id) => $"bundle.{id}.description";

    /// <summary>The translation of <paramref name="key"/>, or <paramref name="english"/> without one.</summary>
    public static string Text(Catalog catalog, string key, string english) => catalog.Text(key) ?? english;

    /// <summary>Puts the translated texts into the contributions of a plugin (in place; the language does not change while the IDE runs).</summary>
    public static void Localize(string pluginId, PluginContributions? contributes, Catalog catalog)
    {
        if (contributes is null || ReferenceEquals(catalog, Catalog.English))
        {
            return;
        }

        foreach (var tool in contributes.Tools)
        {
            tool.Name = Text(catalog, ToolName(pluginId, tool.Id), tool.Name);
            if (tool.Description is { } description)
            {
                tool.Description = Text(catalog, $"plugin.{pluginId}.tool.{tool.Id}.description", description);
            }

            if (tool.Notice is { } notice)
            {
                tool.Notice = Text(catalog, $"plugin.{pluginId}.tool.{tool.Id}.notice", notice);
            }
        }

        foreach (var server in contributes.LanguageServers)
        {
            server.Name = Text(catalog, $"plugin.{pluginId}.server.{server.Id}.name", server.Name);
            if (server.Notice is { } notice)
            {
                server.Notice = Text(catalog, $"plugin.{pluginId}.server.{server.Id}.notice", notice);
            }

            foreach (var (method, answer) in server.Answers)
            {
                if (answer.Message is { } message)
                {
                    answer.Message = Text(catalog, ServerAnswerMessage(pluginId, server.Id, method), message);
                }
            }
        }

        foreach (var debugger in contributes.Debuggers)
        {
            foreach (var check in debugger.Checks)
            {
                check.Message = Text(catalog, DebugCheckMessage(pluginId, debugger.Type, check.Id), check.Message);
            }

            foreach (var filter in debugger.ExceptionFilterLabels.Keys.ToList())
            {
                debugger.ExceptionFilterLabels[filter] = Text(catalog, DebugFilterLabel(pluginId, debugger.Type, filter), debugger.ExceptionFilterLabels[filter]);
            }
        }

        foreach (var runner in contributes.Runners)
        {
            runner.Name = Text(catalog, $"plugin.{pluginId}.runner.{runner.Language}.name", runner.Name);
        }

        foreach (var command in contributes.Commands)
        {
            command.Title = Text(catalog, $"plugin.{pluginId}.command.{command.Id}", command.Title);
        }

        foreach (var view in contributes.Views)
        {
            view.Title = Text(catalog, $"plugin.{pluginId}.view.{view.Id}", view.Title);
            if (view.ToolTip is { } tip)
            {
                view.ToolTip = Text(catalog, $"plugin.{pluginId}.view.{view.Id}.toolTip", tip);
            }
        }
    }
}
