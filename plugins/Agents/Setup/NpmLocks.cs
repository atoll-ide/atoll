using System.IO;

namespace AgentsPlugin.Setup;

/// <summary>
/// The package-lock.json files this plugin ships for its npm agents (npm-locks\ next to the plugin's DLL):
/// with one, the installer runs "npm ci" and gets exactly the locked tree (docs/SECURITY.md, S6).
/// Made by tools/lock_servers.py; a test checks each one against the packages its definition asks for.
/// </summary>
internal static class NpmLocks
{
    public static string PathOf(string name) =>
        Path.Combine(Path.GetDirectoryName(typeof(NpmLocks).Assembly.Location) ?? "", "npm-locks", name + ".json");
}
