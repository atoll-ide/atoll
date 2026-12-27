using Atoll.Core.Localization;

namespace Atoll.Core.Plugins;

/// <summary>The plugin API versions an IDE works with.</summary>
/// <param name="Oldest">Plugins with code inside the IDE written for older ones no longer load. Data and separate processes do not depend on it.</param>
/// <param name="Newest">The IDE's own version.</param>
public readonly record struct ApiRange(int Oldest, int Newest)
{
    public bool NeedsNewerIde(int apiVersion) => apiVersion > Newest;

    /// <param name="runsInIde">A .NET assembly loaded into the IDE ("assembly" in plugin.json).</param>
    public bool NeedsNewerPlugin(int apiVersion, bool runsInIde) => runsInIde && apiVersion < Oldest;

    public bool Allows(int apiVersion, bool runsInIde) => !NeedsNewerIde(apiVersion) && !NeedsNewerPlugin(apiVersion, runsInIde);

    /// <summary>Why a plugin does not fit, for the user; null when it does.</summary>
    public string? Problem(int apiVersion, bool runsInIde)
    {
        if (apiVersion < 1)
        {
            return L.T("package.badApi", "invalid apiVersion: {0}", apiVersion);
        }

        if (NeedsNewerIde(apiVersion))
        {
            return L.T("plugin.manifest.newerIde", "the plugin needs a newer IDE (API {0}; this IDE knows up to {1})", apiVersion, Newest);
        }

        return NeedsNewerPlugin(apiVersion, runsInIde)
            ? L.T("plugin.manifest.olderPlugin", "the plugin is too old for this IDE and needs an update (API {0}; this IDE works with {1} and newer)", apiVersion, Oldest)
            : null;
    }
}
