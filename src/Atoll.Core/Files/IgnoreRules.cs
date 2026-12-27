using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Atoll.Core.Files;

/// <summary>
/// Exclusion rules in the style of <c>.gitignore</c>: <c>#</c> comments, <c>!</c> to include again,
/// a trailing <c>/</c> for folders only, a leading or inner <c>/</c> anchors to the root,
/// <c>*</c>, <c>?</c>, <c>**</c> and <c>[abc]</c>. As in git, a file inside an excluded folder
/// cannot be included again. Paths are relative, with <c>/</c> or <c>\</c>.
/// </summary>
[PluginApi]
public sealed class IgnoreRules
{
    private sealed record Rule(Regex Regex, bool Negate, bool DirectoryOnly);

    private readonly List<Rule> _rules = new();
    private readonly List<string> _patterns = new();

    public static IgnoreRules None { get; } = new(Array.Empty<string>());

    /// <param name="ignoreCase">Windows-style matching (git's default there).</param>
    public IgnoreRules(IEnumerable<string> lines, bool ignoreCase = true)
    {
        var options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        foreach (var raw in lines)
        {
            if (Parse(raw, options) is { } rule)
            {
                _rules.Add(rule);
                _patterns.Add(raw.Trim());
            }
        }
    }

    /// <summary>The rules that were understood, as written.</summary>
    public IReadOnlyList<string> Patterns => _patterns;

    public bool IsEmpty => _rules.Count == 0;

    /// <summary>True if the path or one of its parent folders is excluded.</summary>
    public bool IsIgnored(string relativePath, bool isDirectory)
    {
        if (_rules.Count == 0)
        {
            return false;
        }

        var path = relativePath.Replace('\\', '/').Trim('/');
        if (path.Length == 0)
        {
            return false;
        }

        for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
        {
            if (Matches(path[..slash], isDirectory: true))
            {
                return true;
            }
        }

        return Matches(path, isDirectory);
    }

    private bool Matches(string path, bool isDirectory)
    {
        var ignored = false;
        foreach (var rule in _rules)
        {
            if (rule.DirectoryOnly && !isDirectory)
            {
                continue;
            }

            if (ignored == rule.Negate && rule.Regex.IsMatch(path))
            {
                ignored = !rule.Negate;
            }
        }

        return ignored;
    }

    private static Rule? Parse(string raw, RegexOptions options)
    {
        var line = raw.TrimEnd();
        if (line.Length == 0 || line[0] == '#')
        {
            return null;
        }

        var negate = false;
        if (line[0] == '!')
        {
            negate = true;
            line = line[1..];
        }
        else if (line.StartsWith("\\!", StringComparison.Ordinal) || line.StartsWith("\\#", StringComparison.Ordinal))
        {
            line = line[1..];
        }

        line = line.Replace('\\', '/');
        var directoryOnly = line.EndsWith('/');
        line = line.TrimEnd('/');
        if (line.Length == 0)
        {
            return null;
        }

        var anchored = line.Contains('/');
        line = line.TrimStart('/');
        if (line.Length == 0)
        {
            return null;
        }

        var regex = new StringBuilder("^");
        if (!anchored)
        {
            regex.Append("(?:.*/)?");
        }

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '*')
            {
                var doubleStar = i + 1 < line.Length && line[i + 1] == '*';
                var atSegmentStart = i == 0 || line[i - 1] == '/';
                if (doubleStar && atSegmentStart && (i + 2 == line.Length || line[i + 2] == '/'))
                {
                    if (i + 2 == line.Length)
                    {
                        regex.Append(".*"); // "a/**": everything inside
                        i++;
                    }
                    else
                    {
                        regex.Append("(?:.*/)?"); // "**/" : any number of folders, also none
                        i += 2;
                    }
                }
                else
                {
                    regex.Append("[^/]*");
                    while (i + 1 < line.Length && line[i + 1] == '*')
                    {
                        i++;
                    }
                }
            }
            else if (c == '?')
            {
                regex.Append("[^/]");
            }
            else if (c == '[' && line.IndexOf(']', i + 1) is var close && close > i + 1)
            {
                var body = line[(i + 1)..close];
                regex.Append('[');
                if (body[0] == '!')
                {
                    regex.Append('^');
                    body = body[1..];
                }

                regex.Append(body.Replace("\\", "\\\\").Replace("[", "\\["));
                regex.Append(']');
                i = close;
            }
            else
            {
                regex.Append(Regex.Escape(c.ToString()));
            }
        }

        regex.Append('$');
        return new Rule(new Regex(regex.ToString(), options), negate, directoryOnly);
    }
}
