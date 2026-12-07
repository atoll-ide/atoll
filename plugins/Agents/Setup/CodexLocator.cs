using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace AgentsPlugin.Setup;

/// <summary>A codex.exe found on the machine and where it comes from ("PATH", "VS Code"…).</summary>
public sealed record CodexCopy(string Path, string Source, Version? Version);

/// <summary>
/// Finds the Codex program the user already has, so the adapter can run it instead of downloading
/// another ~550 MB copy: codex.exe on PATH, then the newest one inside OpenAI's extension for VS Code and
/// its relatives (Insiders, Cursor, Windsurf), which ships the same program. Nothing is copied: the
/// adapter is pointed at the file where it is (CODEX_PATH).
/// </summary>
public static class CodexLocator
{
    /// <summary>Editors whose extension folders may have OpenAI's extension, and how the user knows them.</summary>
    private static readonly (string Folder, string Name)[] Editors =
    [
        (".vscode", "VS Code"),
        (".vscode-insiders", "VS Code Insiders"),
        (".cursor", "Cursor"),
        (".windsurf", "Windsurf"),
    ];

    /// <summary>The extension's folder name starts with this, then the version and the platform: openai.chatgpt-26.1120.50957-win32-x64.</summary>
    private const string ExtensionPrefix = "openai.chatgpt-";

    /// <summary>Every copy found, best first: PATH, then the editors' copies, newest first.</summary>
    public static IReadOnlyList<CodexCopy> FindAll() =>
        FindAll(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries),
            PlatformSuffix());

    /// <param name="platformSuffix">The extension's platform for this machine: "win32-x64" or "win32-arm64".</param>
    public static IReadOnlyList<CodexCopy> FindAll(string userProfile, IEnumerable<string> pathFolders, string platformSuffix)
    {
        var found = new List<CodexCopy>();
        foreach (var folder in pathFolders)
        {
            try
            {
                // A relative entry ("." or "bin") means "wherever the IDE happens to be": not a place to run programs from.
                if (!System.IO.Path.IsPathFullyQualified(folder.Trim('"')))
                {
                    continue;
                }

                var program = System.IO.Path.Combine(folder.Trim('"'), "codex.exe");
                if (File.Exists(program) && found.All(f => !SamePath(f.Path, program)))
                {
                    found.Add(new CodexCopy(System.IO.Path.GetFullPath(program), "PATH", null));
                }
            }
            catch (ArgumentException)
            {
                // a broken PATH entry
            }
        }

        var fromEditors = new List<CodexCopy>();
        foreach (var (editorFolder, name) in Editors)
        {
            var extensions = System.IO.Path.Combine(userProfile, editorFolder, "extensions");
            if (!Directory.Exists(extensions))
            {
                continue;
            }

            foreach (var dir in SafeDirectories(extensions, ExtensionPrefix + "*-" + platformSuffix))
            {
                var bin = System.IO.Path.Combine(dir, "bin");
                var program = SafeDirectories(bin, "*")
                    .Select(d => System.IO.Path.Combine(d, "codex.exe"))
                    .FirstOrDefault(File.Exists);
                if (program is not null)
                {
                    fromEditors.Add(new CodexCopy(program, name, VersionOf(System.IO.Path.GetFileName(dir), platformSuffix)));
                }
            }
        }

        found.AddRange(fromEditors.OrderByDescending(c => c.Version ?? new Version(0, 0)));
        return found;
    }

    /// <summary>"openai.chatgpt-26.1120.50957-win32-x64" → 26.1120.50957.</summary>
    public static Version? VersionOf(string folderName, string platformSuffix)
    {
        var text = folderName[ExtensionPrefix.Length..^(platformSuffix.Length + 1)];
        return Version.TryParse(text, out var version) ? version : null;
    }

    public static string PlatformSuffix() =>
        RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "win32-arm64" : "win32-x64";

    private static IEnumerable<string> SafeDirectories(string folder, string pattern)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.GetDirectories(folder, pattern) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
