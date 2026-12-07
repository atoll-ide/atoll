using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Atoll.Core.Editing;

/// <summary>
/// Files a source file refers to by a path in a string: <c>import data from './config.json'</c>,
/// <c>require('../lib/x')</c>, <c>@import 'vars'</c> (also <c>_vars.scss</c>), <c>&lt;script src="app.js"&gt;</c>,
/// <c>include 'header.php'</c>, <c>#include "x.h"</c>, <c>open('data.json')</c>. Only files that exist count.
/// Their words are offered in completion as the file's context.
/// </summary>
public static class ReferencedFiles
{
    public const int DefaultMaxFiles = 20;

    /// <summary>Only the start of a very big file is looked at (imports are at the top anyway).</summary>
    private const int MaxScannedLength = 500_000;

    /// <summary>Different strings tried at most: keeps a file full of string literals cheap.</summary>
    private const int MaxCandidates = 300;

    private static readonly Regex Quoted = new(@"([""'`])([^""'`\r\n<>|?*]{1,240})\1", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

    /// <summary>Tried in this order after the file's own extension, for paths written without one.</summary>
    private static readonly string[] CommonExtensions =
    {
        ".json", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs", ".vue", ".scss", ".sass", ".css", ".less", ".php", ".py", ".h", ".hpp",
    };

    private static readonly HashSet<string> StyleExtensions = new(StringComparer.OrdinalIgnoreCase) { ".scss", ".sass", ".less", ".css" };

    /// <param name="text">The file's text.</param>
    /// <param name="filePath">The file itself: relative paths start at its folder.</param>
    /// <param name="rootFolder">The project folder, for paths starting with "/"; may be null.</param>
    /// <param name="fileExists">File.Exists, replaceable in tests.</param>
    public static IReadOnlyList<string> Find(string text, string filePath, string? rootFolder, Func<string, bool> fileExists,
        int maxFiles = DefaultMaxFiles)
    {
        var result = new List<string>();
        var folder = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(folder))
        {
            return result;
        }

        var ownExtension = Path.GetExtension(filePath);
        var isStyle = StyleExtensions.Contains(ownExtension);
        var tried = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(filePath) };

        IEnumerable<Match> matches;
        try
        {
            matches = Quoted.Matches(text.Length > MaxScannedLength ? text[..MaxScannedLength] : text).ToList();
        }
        catch (RegexMatchTimeoutException)
        {
            return result;
        }

        foreach (var match in matches)
        {
            var value = match.Groups[2].Value.Trim();
            if (!LooksLikePath(value, isStyle) || !tried.Add(value))
            {
                continue;
            }

            if (tried.Count > MaxCandidates)
            {
                break;
            }

            foreach (var candidate in Candidates(value, folder, rootFolder, ownExtension, isStyle))
            {
                if (fileExists(candidate))
                {
                    if (seen.Add(candidate))
                    {
                        result.Add(candidate);
                    }

                    break;
                }
            }

            if (result.Count >= maxFiles)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>
    /// A relative or absolute path, not a URL, a package name, an anchor or a sentence. Bare names
    /// ("vars") count only in style sheets, where <c>@import 'vars'</c> means a file.
    /// </summary>
    public static bool LooksLikePath(string value, bool bareNamesAreFiles = false)
    {
        if (value.Length == 0 || value.Contains("://", StringComparison.Ordinal) || value[0] is '#' or '@' or '$' or '%' or '{'
            || value.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // A colon only as a drive letter: "C:\x" yes, "sass:math" or "a: b" no.
        var colon = value.IndexOf(':');
        if (colon >= 0 && !(colon == 1 && char.IsLetter(value[0]) && value.Length > 2 && value[2] is '/' or '\\'))
        {
            return false;
        }

        if (value.Contains("  ", StringComparison.Ordinal) || value.EndsWith('.') || value.EndsWith('/'))
        {
            return false;
        }

        var hasSeparator = value.Contains('/') || value.Contains('\\');
        var hasExtension = Path.GetExtension(value) is { Length: > 1 and <= 6 } extension && extension.Skip(1).All(char.IsLetterOrDigit);
        if (hasSeparator || hasExtension)
        {
            return !value.Contains(' ') || hasExtension; // "a b/c d" is more likely text than a path
        }

        return bareNamesAreFiles && value.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');
    }

    /// <summary>Paths to try for one string, first match wins.</summary>
    private static IEnumerable<string> Candidates(string value, string folder, string? rootFolder, string ownExtension, bool isStyle)
    {
        string full;
        try
        {
            var normalized = value.Replace('\\', '/');
            full = Path.IsPathRooted(value) && !normalized.StartsWith('/')
                ? Path.GetFullPath(value)
                : normalized.StartsWith('/')
                    ? rootFolder is null ? "" : Path.GetFullPath(Path.Combine(rootFolder, normalized.TrimStart('/')))
                    : Path.GetFullPath(Path.Combine(folder, normalized));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            yield break;
        }

        if (full.Length == 0)
        {
            yield break;
        }

        yield return full;
        if (Path.GetExtension(value).Length > 1 && !isStyle)
        {
            yield break; // "data.json": exactly that file
        }

        if (value.Contains(' '))
        {
            yield break;
        }

        var extensions = new[] { ownExtension }.Concat(CommonExtensions).Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (isStyle)
        {
            // Sass/Less: "vars" or "base/vars" → vars.scss or the partial _vars.scss.
            var dir = Path.GetDirectoryName(full) ?? folder;
            var name = Path.GetFileName(full);
            foreach (var extension in extensions.Where(StyleExtensions.Contains))
            {
                yield return full + extension;
                yield return Path.Combine(dir, "_" + name + extension);
            }

            yield break;
        }

        foreach (var extension in extensions)
        {
            yield return full + extension;
        }

        foreach (var extension in new[] { ".ts", ".tsx", ".js", ".jsx" })
        {
            yield return Path.Combine(full, "index" + extension);
        }
    }
}

/// <summary>Languages whose words are useful to each other (a .tsx file uses names from .ts files).</summary>
public static class LanguageFamilies
{
    private static readonly string[][] Families =
    {
        new[] { "typescript", "typescriptreact", "javascript", "javascriptreact", "vue" },
        new[] { "css", "scss", "less", "sass" },
        new[] { "c", "cpp" },
        new[] { "json", "jsonc" },
        new[] { "html", "php" },
    };

    public static bool AreRelated(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
        || Families.Any(f => f.Contains(a, StringComparer.OrdinalIgnoreCase) && f.Contains(b, StringComparer.OrdinalIgnoreCase));
}
