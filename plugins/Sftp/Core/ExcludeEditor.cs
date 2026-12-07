using System;
using System.Collections.Generic;
using System.Linq;
using Atoll.Core.Files;

namespace SftpPlugin.Core;

/// <summary>
/// Turns ticking a file or folder in the exclusions tree into .gitignore-style rules: an unticked item
/// gets an anchored rule ("/wp-content/uploads/"), ticking it back removes that rule or, if a pattern
/// still excludes it (say "node_modules/"), adds an exception ("!/node_modules/").
/// </summary>
public static class ExcludeEditor
{
    /// <summary>The rule that names exactly this item from the sync folder's root.</summary>
    public static string RuleFor(string relativePath, bool isDirectory) =>
        "/" + relativePath.Trim('/') + (isDirectory ? "/" : "");

    public static bool IsExcluded(IReadOnlyList<string> rules, string relativePath, bool isDirectory) =>
        new IgnoreRules(rules).IsIgnored(relativePath.Trim('/'), isDirectory);

    /// <summary>The rules after the item was ticked (<paramref name="excluded"/> false) or unticked.</summary>
    public static List<string> Set(IReadOnlyList<string> rules, string relativePath, bool isDirectory, bool excluded)
    {
        var own = RuleFor(relativePath, isDirectory);
        var exception = "!" + own;
        var result = rules.Where(r => r.Trim() != own && r.Trim() != exception).ToList();
        if (IsExcluded(result, relativePath, isDirectory) != excluded)
        {
            result.Add(excluded ? own : exception);
        }

        return result;
    }

    /// <summary>A parent folder is excluded: the item cannot be ticked on its own (git works the same way).</summary>
    public static bool ParentExcluded(IReadOnlyList<string> rules, string relativePath)
    {
        var rulesSet = new IgnoreRules(rules);
        var parts = relativePath.Trim('/').Split('/');
        for (var i = 1; i < parts.Length; i++)
        {
            if (rulesSet.IsIgnored(string.Join('/', parts.Take(i)), isDirectory: true))
            {
                return true;
            }
        }

        return false;
    }
}
