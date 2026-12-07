using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AgentsPlugin.Setup;

/// <summary>
/// Finds the official Claude Code program the user installed: on PATH (claude.exe, or claude.cmd from npm),
/// then where Anthropic's installer puts it (%USERPROFILE%\.local\bin\claude.exe — it may not be on PATH
/// yet in a running IDE), then npm's global folder. The IDE runs it as it is, in a terminal tab: its sign-in
/// and its tokens stay its own (see CLAUDE.md, "ИИ-чат").
/// </summary>
public static class ClaudeCodeLocator
{
    /// <summary>Anthropic's install guide (install commands, PATH fixes).</summary>
    public const string SetupUrl = "https://code.claude.com/docs/en/setup";

    /// <summary>Anthropic's official installer for Windows, run in PowerShell (from the guide above, checked 06.12.2026).</summary>
    public const string InstallCommand = "irm https://claude.ai/install.ps1 | iex";

    public static string? Find() =>
        Find(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));

    public static string? Find(string userProfile, string appData, IEnumerable<string> pathFolders)
    {
        var folders = pathFolders.Select(f => f.Trim('"'))
            // A relative entry means "wherever the IDE happens to be" — maybe the project: not a place to run programs from.
            .Where(f => f.Length > 0 && Path.IsPathFullyQualified(f))
            .ToList();
        foreach (var name in new[] { "claude.exe", "claude.cmd" })
        {
            foreach (var folder in folders)
            {
                if (Existing(Path.Combine(folder, name)) is { } found)
                {
                    return found;
                }
            }
        }

        return Existing(Path.Combine(userProfile, ".local", "bin", "claude.exe"))
               ?? Existing(Path.Combine(appData, "npm", "claude.cmd"));
    }

    private static string? Existing(string path)
    {
        try
        {
            return File.Exists(path) ? Path.GetFullPath(path) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null; // a broken PATH entry
        }
    }
}
