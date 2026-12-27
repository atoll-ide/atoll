using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Atoll.App.Extensions;
using Atoll.Core.Plugins;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.App.Plugins;

/// <summary>A plugin found in the plugins folder, loaded or not.</summary>
public sealed class PluginInfo
{
    public PluginInfo(PluginManifest manifest, string folder)
    {
        Manifest = manifest;
        Folder = folder;
    }

    public PluginManifest Manifest { get; }
    public string Folder { get; }

    /// <summary>Created on first activation and kept: .NET cannot unload it until the IDE restarts.</summary>
    public IIdePlugin? Instance { get; internal set; }

    public bool IsActive { get; internal set; }

    /// <summary>Why the plugin could not be read, loaded or activated; null if all is well.</summary>
    public string? Error { get; internal set; }

    /// <summary>plugin.json could not be read: there is nothing to turn on.</summary>
    public bool IsBroken { get; internal set; }

    /// <summary>Installed by the user (from a file or the catalog) into the data folder: can be removed.</summary>
    public bool IsUserInstalled { get; internal set; }

    /// <summary>Turned off after it was loaded: its code stays in memory until a restart (an extension process just ends).</summary>
    public bool NeedsRestartToFreeMemory => Instance is not null and not ProcessPlugin && !IsActive;

    /// <summary>
    /// The version already installed over this one that waits for a restart (this one's code is loaded);
    /// null if there is none.
    /// </summary>
    public string? WaitingVersion { get; internal set; }

    /// <summary>Ids of the palette commands it added when it was turned on, in that order.</summary>
    public List<string> CommandIds { get; } = new();

    /// <summary>Can be replaced or removed without a restart: only data, or a separate process.</summary>
    public bool CanUnload => Instance is null or ProcessPlugin;
}

/// <summary>
/// Finds plugins in <c>plugins/*/plugin.json</c> (the user's ones, installed from a file or the catalog
/// into the data folder, first; then those next to the IDE) and loads the enabled ones. A user's plugin
/// wins over a built-in one with the same id: that is how a built-in plugin gets updated.
/// A plugin assembly goes into the default load context, so it shares Avalonia, Atoll.Sdk and Atoll.Core
/// with the IDE (one copy, same types); its own extra dependencies are found in its folder.
/// A plugin that is never enabled is never loaded.
/// </summary>
public sealed class PluginManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string _folder;
    private readonly string? _userFolder;
    private readonly List<PluginInfo> _plugins = new();
    private readonly List<AssemblyDependencyResolver> _resolvers = new();

    /// <param name="folder">Plugins that come with the IDE.</param>
    /// <param name="userFolder">Plugins the user installed; null for none.</param>
    public PluginManager(string folder, string? userFolder = null)
    {
        _folder = folder;
        _userFolder = userFolder;
        AssemblyLoadContext.Default.Resolving += ResolveFromPluginFolders;
    }

    public string Folder => _folder;

    /// <summary>Where installed plugins go (the plugins folder in the user's data folder).</summary>
    public string? UserFolder => _userFolder;

    public IReadOnlyList<PluginInfo> Plugins => _plugins;

    /// <summary>The plugin that is being turned on right now: what the host gets, it gets from this one.</summary>
    public PluginInfo? Activating { get; private set; }

    /// <summary>An extension process started, stopped or crashed (UI thread): the plugins page shows it.</summary>
    public Action? ExtensionStateChanged { get; set; }

    /// <summary>Where extensions keep their own files: &lt;data folder&gt;\&lt;id&gt;.</summary>
    public string ExtensionDataFolder { get; set; } = Path.Combine(Path.GetTempPath(), "ide-extension-data");

    /// <summary>
    /// Reads the manifests. Only small JSON files are touched here, no assemblies. Updates and removals
    /// that had to wait for a restart are finished first.
    /// </summary>
    /// <param name="applyPending">false while other windows are open: they use these files.</param>
    public void Discover(bool applyPending = true)
    {
        if (_userFolder is not null)
        {
            try
            {
                if (applyPending)
                {
                    PluginPackage.ApplyPending(_userFolder);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Whatever is left is retried at the next start.
            }

            DiscoverIn(_userFolder, user: true);
        }

        DiscoverIn(_folder, user: false);
    }

    private void DiscoverIn(string folder, bool user)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var dir in Directory.EnumerateDirectories(folder).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            AddFolder(dir, user);
        }
    }

    /// <summary>
    /// Reads one plugin folder and adds it to the list (also after an install). Null for a folder that is
    /// not a plugin, waits for removal, or whose id is taken by a plugin found earlier.
    /// </summary>
    public PluginInfo? AddFolder(string dir, bool user)
    {
        var name = Path.GetFileName(dir);
        var manifestPath = Path.Combine(dir, "plugin.json");
        if (name.StartsWith('.') || name.EndsWith(PluginPackage.PendingSuffix, StringComparison.Ordinal)
            || !File.Exists(manifestPath) || PluginPackage.IsMarkedForRemoval(dir))
        {
            return null;
        }

        PluginInfo info;
        try
        {
            var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath), JsonOptions)
                           ?? throw new InvalidDataException(L.T("plugin.manifest.empty", "empty plugin.json"));
            if (manifest.Id.Length == 0)
            {
                throw new InvalidDataException(L.T("plugin.manifest.noId", "plugin.json has no id"));
            }

            if (manifest.Assembly.Length > 0 && manifest.EntryType.Length == 0)
            {
                throw new InvalidDataException(L.T("plugin.manifest.noEntryType", "plugin.json has assembly but no entryType"));
            }

            if (manifest.Process is { } process)
            {
                if (manifest.Assembly.Length > 0)
                {
                    throw new InvalidDataException(L.T("plugin.manifest.assemblyAndProcess", "plugin.json has both assembly and process — it needs one of them"));
                }

                if (string.IsNullOrWhiteSpace(process.Command))
                {
                    throw new InvalidDataException(L.T("plugin.manifest.noCommand", "plugin.json has no command in process"));
                }

                if (manifest.ApiVersion < 2)
                {
                    throw new InvalidDataException(L.T("plugin.manifest.processApi", "process needs apiVersion 2"));
                }
            }

            if (!manifest.HasCode && manifest.Contributes is null or { IsEmpty: true })
            {
                throw new InvalidDataException(L.T("plugin.manifest.nothing", "plugin.json has neither assembly nor contributes"));
            }

            if (manifest.ApiVersion > IdeApi.Version)
            {
                throw new InvalidDataException(L.T("plugin.manifest.newerIde", "the plugin needs a newer IDE (API {0}; this IDE knows up to {1})", manifest.ApiVersion, IdeApi.Version));
            }

            if (manifest.Name.Length == 0)
            {
                manifest.Name = manifest.Id;
            }

            if (_plugins.Any(p => p.Manifest.Id == manifest.Id))
            {
                return null; // the same plugin twice: the first folder wins (the user's before the built-in)
            }

            manifest.Localize(Atoll.Core.Localization.L.Current); // a no-op at startup: the language is read after the manifests (Startup)
            info = new PluginInfo(manifest, dir) { IsUserInstalled = user };
        }
        catch (Exception ex)
        {
            info = new PluginInfo(new PluginManifest { Id = name, Name = name }, dir)
            {
                Error = L.T("plugin.manifest.unreadable", "Could not read plugin.json: {0}", ex.Message),
                IsBroken = true,
                IsUserInstalled = user,
            };
        }

        _plugins.Add(info);
        return info;
    }

    /// <summary>Forgets a plugin (it was turned off and removed, or is being replaced).</summary>
    public void Remove(PluginInfo plugin) => _plugins.Remove(plugin);

    /// <summary>The built-in plugin with this id next to the IDE, if any: shown again after the user's copy is removed.</summary>
    public PluginInfo? AddBuiltIn(string id)
    {
        if (!Directory.Exists(_folder))
        {
            return null;
        }

        foreach (var dir in Directory.EnumerateDirectories(_folder))
        {
            var manifestPath = Path.Combine(dir, "plugin.json");
            try
            {
                if (File.Exists(manifestPath) &&
                    JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath), JsonOptions)?.Id == id)
                {
                    return AddFolder(dir, user: false);
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
            }
        }

        return null;
    }

    /// <summary>Loads the plugin (first time only) and activates it. False if something failed (see Error).</summary>
    public bool Activate(PluginInfo plugin, IIdeHost host)
    {
        if (plugin.IsActive)
        {
            return true;
        }

        if (plugin.IsBroken)
        {
            return false;
        }

        if (!plugin.Manifest.HasCode)
        {
            // Only data: the IDE reads its contributions from the manifest, nothing to load.
            plugin.IsActive = true;
            plugin.Error = null;
            return true;
        }

        try
        {
            if (plugin.Manifest.IsProcess)
            {
                // A new one each time: the old process was ended when the plugin was turned off.
                plugin.Instance = new ProcessPlugin(plugin.Manifest, plugin.Folder,
                    Path.Combine(ExtensionDataFolder, plugin.Manifest.Id), () => ExtensionStateChanged?.Invoke());
            }
            else if (plugin.Instance is null)
            {
                var path = Path.Combine(plugin.Folder, plugin.Manifest.Assembly);
                _resolvers.Add(new AssemblyDependencyResolver(path));
                var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
                var type = assembly.GetType(plugin.Manifest.EntryType, throwOnError: true)!;
                plugin.Instance = (IIdePlugin)(Activator.CreateInstance(type)
                                               ?? throw new InvalidOperationException(L.T("plugin.createFailed", "could not create {0}", type.FullName)));
            }

            plugin.CommandIds.Clear();
            Activating = plugin;
            plugin.Instance.Activate(host);
            plugin.IsActive = true;
            plugin.Error = null;
            return true;
        }
        catch (Exception ex)
        {
            plugin.Error = ex.Message;
            if (plugin.Instance is not null)
            {
                // Take back whatever it managed to add before failing.
                try { plugin.Instance.Deactivate(); } catch (Exception) { }
            }

            return false;
        }
        finally
        {
            Activating = null;
        }
    }

    public void Deactivate(PluginInfo plugin)
    {
        if (!plugin.IsActive)
        {
            return;
        }

        if (plugin.Instance is null)
        {
            plugin.IsActive = false; // a data-only plugin
            return;
        }

        plugin.IsActive = false;
        try
        {
            plugin.Instance.Deactivate();
        }
        catch (Exception ex)
        {
            plugin.Error = L.T("plugin.deactivateError", "Error while disabling: {0}", ex.Message);
        }
    }

    /// <summary>
    /// Called only for assemblies the IDE itself does not have (a plugin's own libraries,
    /// e.g. an SFTP client): looks for them next to the plugins that are loaded.
    /// </summary>
    private Assembly? ResolveFromPluginFolders(AssemblyLoadContext context, AssemblyName name)
    {
        foreach (var resolver in _resolvers)
        {
            if (resolver.ResolveAssemblyToPath(name) is { } path)
            {
                return context.LoadFromAssemblyPath(path);
            }
        }

        return null;
    }
}
