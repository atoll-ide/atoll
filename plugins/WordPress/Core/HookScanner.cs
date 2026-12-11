using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace WordPressPlugin.Core;

/// <summary>Whether code hooks into a hook or fires it.</summary>
public enum HookUse
{
    /// <summary>add_action / add_filter.</summary>
    Adds,

    /// <summary>do_action / apply_filters (and their _ref_array, _deprecated forms).</summary>
    Fires,

    /// <summary>remove_action / remove_filter / has_action / has_filter.</summary>
    Other,
}

/// <summary>One place a hook is named: the call, the file and the 0-based line and column.</summary>
public sealed record HookPlace(string Hook, string Function, HookUse Use, string File, int Line, int Column);

/// <summary>
/// Finds the actions and filters of a WordPress folder by text: calls like <c>add_action( 'init', … )</c> with
/// the hook's name written as a string. Names built at run time keep their written form
/// (<c>"save_post_{$post-&gt;post_type}"</c>). No server needed, a site of 3,000 files takes about a second.
/// </summary>
public static partial class HookScanner
{
    /// <summary>Folders not looked into: dependencies, uploads, caches, version control.</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", "node_modules", "vendor", "uploads", "cache", ".idea", ".vscode", ".ide",
    };

    public const long MaxFileSize = 2_000_000;

    [GeneratedRegex("""\b(add_action|add_filter|do_action|do_action_ref_array|do_action_deprecated|apply_filters|apply_filters_ref_array|apply_filters_deprecated|remove_action|remove_filter|remove_all_actions|remove_all_filters|has_action|has_filter)\s*\(\s*(?:'((?:[^'\\\r\n]|\\.)+)'|"((?:[^"\\\r\n]|\\.)+)")""")]
    private static partial Regex Call();

    /// <summary>The hook calls in one file's text.</summary>
    public static IEnumerable<HookPlace> InText(string text, string file)
    {
        var line = 0;
        var lineStart = 0;
        var scanned = 0;
        foreach (Match m in Call().Matches(text))
        {
            for (; scanned < m.Index; scanned++)
            {
                if (text[scanned] == '\n')
                {
                    line++;
                    lineStart = scanned + 1;
                }
            }

            var function = m.Groups[1].Value;
            var hook = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            var use = function.StartsWith("add_", StringComparison.Ordinal) ? HookUse.Adds
                : function.StartsWith("do_", StringComparison.Ordinal) || function.StartsWith("apply_", StringComparison.Ordinal) ? HookUse.Fires
                : HookUse.Other;
            yield return new HookPlace(hook, function, use, file, line, m.Index - lineStart);
        }
    }

    /// <summary>The PHP files of a folder that are looked at.</summary>
    public static IEnumerable<string> PhpFiles(string folder, CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            string[] files, folders;
            try
            {
                files = Directory.GetFiles(current, "*.php");
                folders = Directory.GetDirectories(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
            }

            foreach (var sub in folders.Reverse())
            {
                if (!Skipped.Contains(Path.GetFileName(sub)) && (new DirectoryInfo(sub).Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    pending.Push(sub);
                }
            }
        }
    }

    /// <summary>All the hook calls under a folder.</summary>
    public static List<HookPlace> Scan(string folder, CancellationToken cancellationToken)
    {
        var places = new List<HookPlace>();
        foreach (var file in PhpFiles(folder, cancellationToken))
        {
            places.AddRange(ScanFile(file));
        }

        return places;
    }

    /// <summary>The hook calls of one file on disk (none when it cannot be read or is too big).</summary>
    public static IEnumerable<HookPlace> ScanFile(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists && info.Length <= MaxFileSize ? InText(File.ReadAllText(file), file).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
