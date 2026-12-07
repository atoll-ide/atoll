using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Atoll.Core.Terminal;

/// <summary>
/// Makes the shell mark its prompt with invisible escape sequences, the same ones VS Code and
/// Windows Terminal use: OSC 133;A (prompt starts), OSC 133;B (input starts) and
/// OSC 633;P;Cwd=... (current folder). The terminal then knows where the typed command begins.
/// Nothing is written to the user's profile files: it is set up only for the started process.
/// </summary>
public static class ShellIntegration
{
    // PowerShell: wrap the existing prompt function (after the user's profile, so oh-my-posh etc. keep working).
    internal const string PowerShellScript = """
        if (-not $global:__IdeShellIntegration) {
            $global:__IdeShellIntegration = $true
            $global:__IdeOriginalPrompt = $function:prompt
            function global:prompt {
                $e = [char]27; $b = [char]7
                $loc = $executionContext.SessionState.Path.CurrentLocation
                $cwd = if ($loc.Provider.Name -eq 'FileSystem') { $loc.ProviderPath } else { '' }
                $text = if ($global:__IdeOriginalPrompt) { & $global:__IdeOriginalPrompt } else { "PS $loc> " }
                "$e]633;P;Cwd=$cwd$b$e]133;A$b$text$e]133;B$b"
            }
        }
        """;

    // bash (Git Bash): runs before every prompt; adds the marks to PS1 once, after the profile set it.
    internal const string BashPromptCommand =
        "printf '\\033]633;P;Cwd=%s\\007' \"$(pwd -W 2>/dev/null || pwd)\"; " +
        "case \"$PS1\" in *'133;B'*) ;; *) PS1='\\[\\033]133;A\\007\\]'\"$PS1\"'\\[\\033]133;B\\007\\]';; esac";

    // cmd: $E is ESC, $P the folder, $G is '>'. Replaces a custom PROMPT, keeps the standard look.
    internal const string CmdPrompt = "$E]633;P;Cwd=$P$E\\$E]133;A$E\\$P$G$E]133;B$E\\";

    /// <summary>Arguments and extra environment variables to start <paramref name="profile"/> with the marks.</summary>
    public static (string[] Arguments, Dictionary<string, string> Environment) Prepare(ShellProfile profile)
    {
        var args = profile.Arguments.ToList();
        var env = new Dictionary<string, string>
        {
            ["TERM"] = "xterm-256color",
            ["COLORTERM"] = "truecolor",
        };

        if (!profile.SupportsIntegration)
        {
            return (args.ToArray(), env);
        }

        switch (profile.Kind)
        {
            case ShellKind.PowerShell:
                // -EncodedCommand avoids every quoting problem; -NoExit keeps the shell open after it.
                var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(PowerShellScript));
                args.AddRange(new[] { "-NoExit", "-EncodedCommand", encoded });
                break;
            case ShellKind.Posix:
                env["PROMPT_COMMAND"] = BashPromptCommand;
                break;
            case ShellKind.Cmd:
                env["PROMPT"] = CmdPrompt;
                break;
        }

        return (args.ToArray(), env);
    }

    /// <summary>The folder from an OSC 633 "P;Cwd=..." payload, or null for other payloads.</summary>
    public static string? ParseCwd(string data)
    {
        if (data.StartsWith("633;", StringComparison.Ordinal))
        {
            data = data[4..];
        }

        const string prefix = "P;Cwd=";
        if (!data.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var path = data[prefix.Length..];
        // Git Bash may report /d/IDE when pwd -W is not available.
        if (OperatingSystem.IsWindows() && path.Length >= 3 && path[0] == '/' && char.IsLetter(path[1]) && path[2] == '/')
        {
            path = $"{char.ToUpperInvariant(path[1])}:\\{path[3..].Replace('/', '\\')}";
        }

        return path.Length == 0 ? null : path;
    }
}
