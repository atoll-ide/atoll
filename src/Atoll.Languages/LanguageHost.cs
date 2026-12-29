using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Atoll.Core.Languages;
using Atoll.Core.Settings;
using Atoll.Languages.Lsp;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.Languages;

/// <summary>
/// The language engine of the IDE, shared by all language plugins: completion from the words of
/// open files, snippets (from the plugins and the user's own in %APPDATA%\Atoll\snippets) and
/// language servers (LSP) for completion and error checking. What exists for which language comes
/// from the enabled language plugins (<see cref="LanguageRegistry"/>); call <see cref="Update"/>
/// when that changes. Highlighting is done by the window itself.
/// </summary>
public sealed class LanguageHost : IDisposable
{
    private readonly IIdeHost _host;
    private readonly List<IDisposable> _registrations = new();
    private readonly List<IDisposable> _serverCommands = new();
    private readonly WordCompletionProvider _words;
    private readonly SnippetCompletionProvider _snippets;
    private readonly LanguageServerManager _servers;
    private readonly ServerInstaller _installer;

    public static string UserSnippetsFolder { get; } = Path.Combine(SettingsStore.Folder, "snippets");

    public LanguageHost(IIdeHost host, LanguageRegistry registry, Func<System.Threading.Tasks.Task<CompilerContext?>>? compilerProvider = null,
        ServerSettingsExtras? serverSettings = null)
    {
        _host = host;

        _words = new WordCompletionProvider(host.Editor, () => host.RootFolder);
        _snippets = new SnippetCompletionProvider(UserSnippetsFolder);
        _snippets.SetPluginFiles(registry.Snippets);

        _registrations.Add(host.Editor.AddCompletionProvider(_snippets));
        _registrations.Add(host.Editor.AddCompletionProvider(_words));
        host.Editor.DocumentClosed += _words.Forget;

        _installer = new ServerInstaller(Path.Combine(SettingsStore.Folder, "plugins"), Path.Combine(SettingsStore.Folder, "packages"),
            new NodeRuntime(Path.Combine(SettingsStore.Folder, "runtime", "node")));
        MoveLegacyInstalls(registry);
        _servers = new LanguageServerManager(host, registry.Servers, _installer, LanguagesSettings.Load(), compilerProvider, serverSettings);
        _registrations.Add(host.Editor.AddCompletionProvider(_servers));
        _registrations.Add(host.Editor.AddHoverProvider(_servers));
        _registrations.Add(host.Editor.AddSignatureHelpProvider(_servers));
        _registrations.Add(host.Editor.AddDefinitionProvider(_servers));
        _registrations.Add(host.Editor.AddLanguageFeatures(_servers));
        AddServerCommands();

        _registrations.Add(host.AddCommand("snippets.reload", L.T("command.snippets.reload", "Snippets: Reload Your Own and Plugins' Snippets"), null, () =>
        {
            _snippets.Reload();
            host.SetStatus(L.T("snippets.reloaded", "Snippets reloaded · yours are in {0}", UserSnippetsFolder));
        }));
        _registrations.Add(host.AddCommand("snippets.openFolder", L.T("command.snippets.openFolder", "Snippets: Open the Folder of Your Snippets"), null, OpenUserSnippetsFolder));
    }

    /// <summary>The language servers of a plugin (for the plugins page).</summary>
    public IReadOnlyList<ServerDefinition> ServersOf(string pluginId) =>
        _servers.Definitions.Where(d => d.PluginId == pluginId).ToList();

    public bool IsInstalled(ServerDefinition definition) => _servers.IsInstalled(definition);

    public System.Threading.Tasks.Task InstallAsync(ServerDefinition definition) => _servers.InstallAsync(definition, askFirst: true, fromUser: true);

    /// <summary>Offers a missing server with the strip above the editor (what and how big) and installs it on "Install".</summary>
    public System.Threading.Tasks.Task OfferInstallAsync(ServerDefinition definition) => _servers.InstallAsync(definition, askFirst: true, fromUser: false);

    /// <summary>The folder with the server's files (${serverDir}) and the one for its data (${pluginDir}).</summary>
    public (string Files, string Data) FoldersOf(ServerDefinition definition) => (_installer.FolderOf(definition), _installer.DataFolderOf(definition));

    /// <summary>
    /// The user turned the plugin on: that is the consent to its servers (their sizes are on the plugins
    /// page), so the missing ones are installed in the background without asking. Those only some projects need
    /// (<see cref="ServerDefinition.WhenFiles"/>) are offered when such a project is opened.
    /// </summary>
    public System.Threading.Tasks.Task InstallMissingOfAsync(string pluginId)
    {
        var missing = ServersOf(pluginId).Where(d => d.WhenFiles.Count == 0 && !_servers.IsInstalled(d)).ToList();
        return missing.Count == 0
            ? System.Threading.Tasks.Task.CompletedTask
            : _servers.InstallAsync(missing, askFirst: false, fromUser: true);
    }

    public System.Threading.Tasks.Task UninstallAsync(ServerDefinition definition) => _servers.UninstallAsync(definition);

    /// <summary>A server was installed or removed.</summary>
    public event Action? ServersChanged
    {
        add => _servers.ServersChanged += value;
        remove => _servers.ServersChanged -= value;
    }

    /// <summary>The default compiler changed, or one was installed or removed: servers for another compiler restart.</summary>
    public System.Threading.Tasks.Task CompilerMayHaveChangedAsync() => _servers.CompilerMayHaveChangedAsync();

    /// <summary>A language plugin was turned on or off.</summary>
    public void Update(LanguageRegistry registry)
    {
        MoveLegacyInstalls(registry);
        _snippets.SetPluginFiles(registry.Snippets);
        _servers.SetDefinitions(registry.Servers);
        AddServerCommands();
    }

    private void AddServerCommands()
    {
        foreach (var command in _serverCommands)
        {
            command.Dispose();
        }

        _serverCommands.Clear();
        foreach (var definition in _servers.Definitions)
        {
            _serverCommands.Add(_host.AddCommand($"languages.installServer.{definition.Name}", L.T("command.languages.installServer", "Languages: Install or Update the Server {0}", definition.Name), null,
                () => _ = _servers.InstallAsync(definition, askFirst: true, fromUser: true)));
            _serverCommands.Add(_host.AddCommand($"languages.removeServer.{definition.Name}", L.T("command.languages.removeServer", "Languages: Remove the Server {0}", definition.Name), null,
                () => _ = _servers.UninstallAsync(definition)));
        }
    }

    /// <summary>Servers installed by older versions into %APPDATA%\Atoll\servers move into their plugin's folder.</summary>
    private void MoveLegacyInstalls(LanguageRegistry registry)
    {
        var legacy = Path.Combine(SettingsStore.Folder, "servers");
        foreach (var definition in registry.Servers)
        {
            _installer.AdoptOldCopies(definition, legacy);
        }
    }

    public void Dispose()
    {
        _host.Editor.DocumentClosed -= _words.Forget;
        foreach (var registration in _registrations.Concat(_serverCommands))
        {
            registration.Dispose();
        }

        _registrations.Clear();
        _serverCommands.Clear();
        _servers.Dispose(); // stops the language server processes
    }

    private void OpenUserSnippetsFolder()
    {
        try
        {
            Directory.CreateDirectory(UserSnippetsFolder);
            Process.Start(new ProcessStartInfo(UserSnippetsFolder) { UseShellExecute = true });
            _host.SetStatus(L.T("snippets.hint", "A <language>.json file in the VS Code snippet format, for example javascript.json or global.json"));
        }
        catch (Exception ex)
        {
            _host.SetStatus(L.T("snippets.openFailed", "Could not open the folder {0}: {1}", UserSnippetsFolder, ex.Message));
        }
    }
}
