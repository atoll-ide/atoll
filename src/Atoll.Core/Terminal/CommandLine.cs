using System.Collections.Generic;
using System.Text;

namespace Atoll.Core.Terminal;

/// <summary>Families of shells that quote and separate paths the same way.</summary>
public enum ShellKind
{
    PowerShell,
    Cmd,
    Posix,
}

/// <summary>A word of a command line. <see cref="Text"/> is without quotes, <see cref="Raw"/> is as typed.</summary>
public sealed record CommandToken(string Text, string Raw, int Start)
{
    public bool IsOption => Text.StartsWith('-') || (Text.StartsWith('/') && Text.Length == 2);
}

/// <summary>
/// Splits the line the user is typing into words. Good enough for completion: quotes ('' and ""),
/// escaped spaces in POSIX shells and command separators (; | &amp;&amp; ||). It does not try to be a
/// full shell parser: only the current command (after the last separator) matters.
/// </summary>
public static class CommandLine
{
    /// <summary>
    /// Words of the last command in <paramref name="line"/>. The last word is the one being typed;
    /// it is empty when the line ends with a space.
    /// </summary>
    public static List<CommandToken> Tokenize(string line, ShellKind shell)
    {
        var tokens = new List<CommandToken>();
        var text = new StringBuilder();
        var start = -1;
        char quote = '\0';

        void Flush(int end)
        {
            if (start >= 0)
            {
                tokens.Add(new CommandToken(text.ToString(), line[start..end], start));
            }

            text.Clear();
            start = -1;
        }

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    // '' inside a PowerShell single-quoted string is one quote.
                    if (shell == ShellKind.PowerShell && c == '\'' && i + 1 < line.Length && line[i + 1] == '\'')
                    {
                        text.Append('\'');
                        i++;
                    }
                    else
                    {
                        quote = '\0';
                    }
                }
                else
                {
                    text.Append(c);
                }

                continue;
            }

            if (c is '"' or '\'')
            {
                if (start < 0)
                {
                    start = i;
                }

                quote = c;
                continue;
            }

            if (shell == ShellKind.Posix && c == '\\' && i + 1 < line.Length)
            {
                start = start < 0 ? i : start;
                text.Append(line[i + 1]);
                i++;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                Flush(i);
                continue;
            }

            if (c is ';' or '|' or '&')
            {
                // A new command starts: the words before it do not matter.
                Flush(i);
                tokens.Clear();
                continue;
            }

            if (start < 0)
            {
                start = i;
            }

            text.Append(c);
        }

        if (start >= 0)
        {
            Flush(line.Length);
        }
        else
        {
            tokens.Add(new CommandToken("", "", line.Length)); // typing a new word after a space
        }

        return tokens;
    }

    /// <summary>Writes a word so the shell reads it back as <paramref name="text"/>, quoting only when needed.</summary>
    public static string Quote(string text, ShellKind shell)
    {
        var needsQuotes = text.Length == 0;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || "'\"`$&()[]{};,|<>@#".Contains(c))
            {
                needsQuotes = true;
                break;
            }
        }

        if (!needsQuotes)
        {
            return text;
        }

        return shell switch
        {
            ShellKind.PowerShell => "'" + text.Replace("'", "''") + "'",
            ShellKind.Cmd => "\"" + text + "\"",
            _ => "'" + text.Replace("'", "'\\''") + "'",
        };
    }
}
