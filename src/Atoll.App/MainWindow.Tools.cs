using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Atoll.App.UI;
using Atoll.Core.Toolchain;
using Atoll.Languages.Tools;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Programs the language plugins need (contributes.tools): where each comes from, installing the IDE's
/// own copy with the user's consent (a strip above the editor or the "Инструменты" page, progress in
/// the status bar) and removing it. After a change the IDE process environment is updated, so
/// terminals and servers started from then on see the tool.
/// </summary>
public partial class MainWindow
{
    private readonly ToolStore _toolStore = new(ToolStore.DefaultFolder);
    private ToolInstaller? _toolInstaller;
    private readonly HashSet<string> _toolsInstalling = new(StringComparer.OrdinalIgnoreCase);

    private ToolInstaller ToolInstaller => _toolInstaller ??= new ToolInstaller(_toolStore);

    /// <summary>Raised on the UI thread after a tool was installed or removed.</summary>
    private event Action? ToolsChanged;

    /// <summary>Whether a tool is being downloaded right now (its button shows that).</summary>
    private bool IsToolInstalling(ToolDefinition definition) => _toolsInstalling.Contains(definition.Key);

    /// <summary>The tools of the enabled plugins with where each comes from, and the IDE's copies no enabled plugin declares.</summary>
    private async Task<PluginToolsView> GetPluginToolsAsync()
    {
        var definitions = _languages.Tools;
        IReadOnlyList<VsInstance> visualStudio = Array.Empty<VsInstance>();
        try
        {
            visualStudio = (await GetToolchainAsync()).VisualStudio;
        }
        catch (Exception)
        {
            // Without Visual Studio's copies the search still covers PATH.
        }

        var lookup = ToolResolver.SystemLookup();
        var statuses = await Task.Run(() => Task.WhenAll(definitions.Select(d => ToolResolver.ResolveAsync(d, _toolStore, lookup, visualStudio))));
        var declared = new HashSet<string>(definitions.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
        var orphans = _toolStore.Installed().Where(t => !declared.Contains(t.Id)).ToList();
        return new PluginToolsView(statuses, orphans);
    }

    /// <summary>
    /// Downloads and installs the IDE's copy of a tool. With <paramref name="askFirst"/> the strip above
    /// the editor asks first (what, how big, from where, the license); a click on "Установить" on the
    /// tools page is the consent itself.
    /// </summary>
    private async Task<bool> InstallToolAsync(ToolDefinition definition, bool askFirst, string? reason = null)
    {
        if (_toolsInstalling.Contains(definition.Key))
        {
            return false; // already downloading
        }

        var requirements = await MissingRequirementsAsync(definition);
        if (askFirst)
        {
            var together = requirements.Count == 0
                ? ""
                : L.T("tools.alsoInstalls", " Together with it:") + " " + string.Join(", ", requirements.Select(r => $"{r.Name} {r.Version}{SizeText(r, " (≈ {0})")}")) + ".";
            // A strip with the same id replaces the previous one (that one answers -1).
            var answer = await ShowBanner("tool-" + definition.Id,
                (reason ?? L.T("tools.needsProgram", "Needs the program {0}", definition.Name)) + L.T("tools.downloadPrompt", ". Download {0} {1}{2} into the IDE's folder?", definition.Name, definition.Version, SizeText(definition, " (≈ {0})")) + together,
                new[] { L.T("tools.install", "Install"), L.T("tools.notNow", "Not Now") },
                ToolDetails(definition));
            if (answer != 0)
            {
                if (answer == 1)
                {
                    StatusText.Text = L.T("tools.notInstalled.later", "{0} is not installed · it can be installed in Settings → Tools", definition.Name);
                }

                return false;
            }
        }

        // Marked before the requirements, so its button already says "устанавливается" while they download.
        if (!_toolsInstalling.Add(definition.Key))
        {
            return false;
        }

        CloseBanner("tool-" + definition.Id, -1);
        try
        {
            // What this tool runs on goes first (Composer → PHP); the answer above covered both.
            foreach (var requirement in requirements)
            {
                if (!await InstallToolAsync(requirement, askFirst: false))
                {
                    StatusText.Text = L.T("tools.needsFirst", "{0} is not installed: {1} is needed first", definition.Name, requirement.Name);
                    return false;
                }
            }

            ToolsChanged?.Invoke(); // the page shows "устанавливается"

            // A release channel (.NET) is looked up now: the exact version, file and checksum.
            ToolDefinition release;
            if (definition.Releases is not null)
            {
                StatusText.Text = L.T("tools.findingLatest", "Finding the latest version of {0} {1}…", definition.Name, definition.Version);
                var (found, problem) = await ToolInstaller.ResolveAsync(definition, CancellationToken.None);
                if (found is null)
                {
                    StatusText.Text = L.T("tools.notInstalled", "{0} is not installed: {1}", definition.Name, problem);
                    return false;
                }

                release = found;
            }
            else
            {
                release = definition;
            }

            var total = release.ApproxSize;
            StatusText.Text = L.T("tools.downloading", "Downloading {0} {1}…", release.Name, release.Version);
            var progress = new Progress<long>(bytes => StatusText.Text =
                L.T("tools.downloading.bytes", "Downloading {0} {1}: {2}", release.Name, release.Version, Megabytes(bytes)) + (total > 0 ? L.T("tools.downloading.total", " of {0}", Megabytes(total)) : "") + "…");

            string? error;
            try
            {
                error = await ToolInstaller.InstallAsync(release, progress, CancellationToken.None);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            if (error is not null)
            {
                StatusText.Text = L.T("tools.notInstalled", "{0} is not installed: {1}", release.Name, error);
                return false;
            }

            ApplyToolEnvironment();
            WindowLink.TellAll(WindowMessage.Refresh);
            _toolchain = null; // the page's search sees the new copy
            StatusText.Text = await ToolInstaller.VerifyAsync(release, CancellationToken.None) is { } trouble
                ? trouble
                : L.T("tools.installed", "{0} {1} installed · visible in new terminals and runs", release.Name, release.Version);
            return true;
        }
        finally
        {
            _toolsInstalling.Remove(definition.Key);
            ToolsChanged?.Invoke();
        }
    }

    /// <summary>The tools <paramref name="definition"/> requires that neither the IDE nor the machine has, in install order.</summary>
    private async Task<IReadOnlyList<ToolDefinition>> MissingRequirementsAsync(ToolDefinition definition)
    {
        var required = definition.Requires
            .Select(id => _languages.Tools.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)))
            .OfType<ToolDefinition>()
            .Where(t => t.Id != definition.Id)
            .ToList();
        if (required.Count == 0)
        {
            return Array.Empty<ToolDefinition>();
        }

        var lookup = ToolResolver.SystemLookup();
        var statuses = await Task.Run(() => Task.WhenAll(required.Select(r => ToolResolver.ResolveAsync(r, _toolStore, lookup))));
        return statuses.Where(s => !s.IsUsable && s.CanInstall).Select(s => s.Definition).ToList();
    }

    /// <summary>
    /// The IDE's tools and its own Node.js (downloaded for the npm language servers: npm and npx come
    /// with it) into the process environment; called at start-up and after every change.
    /// </summary>
    internal static void ApplyToolEnvironment()
    {
        var tools = new ToolStore(ToolStore.DefaultFolder).Installed().ToList();
        if (new Atoll.Languages.Lsp.NodeRuntime(Path.Combine(Atoll.Core.Settings.SettingsStore.Folder, "runtime", "node")).NodePath is { } node
            && !tools.Any(t => t.Id.Equals("node", StringComparison.OrdinalIgnoreCase)))
        {
            var folder = Path.GetDirectoryName(node)!;
            tools.Add(new InstalledTool("node", "Node.js", Path.GetFileName(folder).TrimStart('v'), folder, node, new[] { folder },
                new Dictionary<string, string>()));
        }

        ToolEnvironment.Apply(tools);
    }

    /// <summary>The user's "Удалить" on the tools page: asks, then deletes the IDE's copy.</summary>
    private async Task RemoveToolAsync(InstalledTool tool)
    {
        var answer = await new Atoll.Sdk.UI.ConfirmDialog(L.T("tools.remove.title", "Remove Program"),
                L.T("tools.remove.text", "Remove {0} {1} from the IDE's folder? This folder will be deleted:\n{2}\n\nPrograms installed in the system are not affected.", tool.Name, tool.Version, tool.Folder),
                L.T("tools.remove.button", "Remove"), null)
            .ShowDialog<Atoll.Sdk.UI.ConfirmResult>(this);
        if (answer != Atoll.Sdk.UI.ConfirmResult.Save)
        {
            return;
        }

        // Stop what the tool left running from its folder (dotnet's build servers hold its files).
        if (tool.BeforeRemove.Count > 0)
        {
            StatusText.Text = L.T("tools.stopping", "Stopping processes of {0}…", tool.Name);
            var arguments = string.Join(" ", tool.BeforeRemove.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
            await ToolchainLookup.System.Run(tool.Executable, arguments, TimeSpan.FromSeconds(30), CancellationToken.None);
        }

        RemoveTool(tool.Id, tool.Name, tool.Version);
    }

    private void RemoveTool(string id, string name, string version)
    {
        var error = _toolStore.Remove(id, version);
        ApplyToolEnvironment();
        _toolchain = null;
        StatusText.Text = error is null
            ? L.T("tools.removed", "{0} {1} removed from the IDE's folder", name, version)
            : L.T("tools.removeFailed", "{0} was not removed: {1}", name, error);
        ToolsChanged?.Invoke();
    }

    /// <summary>
    /// After the user turned a plugin on or installed it: its tools that neither the IDE nor the machine
    /// has are offered with a strip (one per tool). Nothing is downloaded without the answer.
    /// </summary>
    private async Task OfferMissingToolsAsync(string pluginId)
    {
        if (_bundlesInstalling)
        {
            return; // the first-run screen already asked about the programs
        }

        var definitions = _languages.Tools.Where(t => t.PluginId == pluginId).ToList();
        if (definitions.Count == 0)
        {
            return;
        }

        var lookup = ToolResolver.SystemLookup();
        var statuses = await Task.Run(() => Task.WhenAll(definitions.Select(d => ToolResolver.ResolveAsync(d, _toolStore, lookup))));
        var plugin = _plugins.Plugins.FirstOrDefault(p => p.Manifest.Id == pluginId)?.Manifest.Name ?? pluginId;
        foreach (var status in statuses.Where(s => !s.IsUsable && s.CanInstall))
        {
            var reason = status.SystemTooOld
                ? L.T("tools.tooOld", "The plugin “{0}” needs {1} {2} or newer; the computer has {3}", plugin, status.Definition.Name, status.Definition.MinVersion, status.SystemCopy!.Version)
                : L.T("tools.missing", "The plugin “{0}” needs the program {1}; the computer does not have it", plugin, status.Definition.Name);
            _ = InstallToolAsync(status.Definition, askFirst: true, reason);
        }
    }

    /// <summary>What the strip's "Подробнее" says: source, folder, checksum, license, the plugin's notice.</summary>
    private static string ToolDetails(ToolDefinition definition)
    {
        var lines = new List<string>();
        if (definition.ForThisMachine() is { } download && Uri.TryCreate(download.Url, UriKind.Absolute, out var uri))
        {
            var what = Atoll.Languages.Lsp.VerifiedDownload.KindOf(download.Url) == Atoll.Languages.Lsp.ArchiveKind.File ? L.T("tools.verify.file", "The file is verified") : L.T("tools.verify.archive", "The archive is verified");
            lines.Add(L.T("tools.details.from", "From: {0}{1}. {2} with SHA-256.", uri.Host, SizeText(definition, ", {0}"), what));
        }
        else if (definition.Releases is { } releases)
        {
            lines.Add(L.T("tools.details.release", "From: the latest release of {0} {1} from {2} (≈ {3});", definition.Name, releases.Channel, releases.Host, Megabytes(releases.Size))
                      + L.T("tools.details.releaseHash", "the version and the {0} checksum come from the official list of releases.", releases.HashName));
        }

        foreach (var part in definition.Parts)
        {
            if (Uri.TryCreate(part.Url, UriKind.Absolute, out var partUri))
            {
                var project = partUri.Host + string.Concat(partUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(x => "/" + x));
                lines.Add(L.T("tools.details.part", "Together with it: {0} ({1}{2}), verified with SHA-256.", project, Path.GetFileName(partUri.AbsolutePath),
                    part.Size > 0 ? ", " + Megabytes(part.Size) : ""));
            }
        }

        var folder = definition.Releases is null ? definition.Key : definition.Id + L.T("tools.details.versionSuffix", "@<version>");
        lines.Add(L.T("tools.details.to", "To: {0}. The program is visible only to the IDE (terminals, runs, language servers); the system PATH is not changed.", Path.Combine(ToolStore.DefaultFolder, folder)));
        if (definition.License is { Length: > 0 } license)
        {
            lines.Add(L.T("tools.details.license", "License: {0}", license));
        }

        if (definition.Notice is { Length: > 0 } notice)
        {
            lines.Add(notice);
        }

        return string.Join("\n", lines);
    }

    private static string SizeText(ToolDefinition definition, string format) =>
        definition.ApproxSize > 0 ? string.Format(format, Megabytes(definition.ApproxSize)) : "";
}
