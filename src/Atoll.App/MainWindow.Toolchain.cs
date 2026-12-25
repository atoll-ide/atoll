using System.Linq;
using System.Threading.Tasks;
using Atoll.App.UI;
using Atoll.Core.Toolchain;

namespace Atoll.App;

/// <summary>Compilers, SDKs and programs for building and running code (the "Инструменты" page).</summary>
public partial class MainWindow
{
    private ToolsPage? _toolsPage;
    private Task<ToolchainReport>? _toolchain;

    /// <summary>
    /// The toolchain search, made once per session on first need (it starts vswhere and every tool
    /// with --version, a few hundred ms) and again when <paramref name="force"/> is set.
    /// </summary>
    private Task<ToolchainReport> GetToolchainAsync(bool force = false)
    {
        if (force || _toolchain is null || _toolchain.IsFaulted)
        {
            _toolchain = Task.Run(() => ToolchainScanner.ScanAsync(ToolchainLookup.System));
        }

        return _toolchain;
    }

    /// <summary>A plugin's icon: its own, or the catalog's for a version installed before icons.</summary>
    private string PluginIconOf(string id) =>
        _plugins.Plugins.FirstOrDefault(p => p.Manifest.Id == id)?.Manifest.Icon is { Length: > 0 } own ? own
        : (_catalogIndex ??= Catalog.Cached())?.Plugins.FirstOrDefault(e => e.Id == id)?.Icon ?? "";

    /// <summary>The name of a plugin that can install the program, but is off or not installed; null without one.</summary>
    private string? PluginOffering(string toolId) =>
        _plugins.Plugins.FirstOrDefault(p => p.Manifest.Contributes?.Tools.Any(t => t.Id == toolId) == true)?.Manifest.Name
        ?? (_catalogIndex ??= Catalog.Cached())?.Plugins.FirstOrDefault(e => e.Tools.Any(t => t.Id == toolId))?.Name;

    /// <summary>The tools page (a section of "Настройки"); the search starts when it is first built.</summary>
    private ToolsPage EnsureToolsPage()
    {
        if (_toolsPage is null)
        {
            _toolsPage = new ToolsPage(GetToolchainAsync, new ToolActions(
                Load: GetPluginToolsAsync,
                Install: definition => InstallToolAsync(definition, askFirst: false),
                Remove: RemoveToolAsync,
                IsInstalling: IsToolInstalling,
                InstalledCopy: _toolStore.FindAny,
                PluginName: id => _plugins.Plugins.FirstOrDefault(p => p.Manifest.Id == id)?.Manifest.Name ?? id,
                PluginIcon: PluginIconOf,
                OfferedBy: PluginOffering,
                Size: Megabytes),
                new CppActions(CppCompilerChoice, SetCppCompilerChoice, InstallMsvcAsync, IsMsvcInstalling),
                new ProxyActions(() => _settings.Proxy, value =>
                {
                    _settings.Proxy = value;
                    Atoll.Core.Settings.SettingsStore.Save(_settings);
                    Atoll.Core.Network.IdeProxy.SetUser(value);
                }));
            ToolsChanged += () => _ = _toolsPage.RefreshPluginToolsAsync();
            _ = _toolsPage.LoadAsync(force: false);
        }

        return _toolsPage;
    }
}
