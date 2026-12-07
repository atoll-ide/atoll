using System;
using System.Collections.Generic;
using System.Linq;

namespace Atoll.Core.Settings;

/// <summary>
/// The halves of the editor as the session keeps them: <see cref="AppSettings.OpenFiles"/> lists the left
/// half's files and then the right half's (<see cref="AppSettings.SplitFiles"/>), so a file open in both
/// halves is in the list twice.
/// </summary>
public static class SplitLayout
{
    /// <summary>
    /// The files of each half, each once per half and in strip order. A file of the right half that is also
    /// on the left is open in both. Without a left half (every file is on the right) there is no split.
    /// </summary>
    public static (List<string> Left, List<string> Right) Read(IReadOnlyList<string> openFiles, IReadOnlyList<string> splitFiles)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var right = splitFiles.Distinct(comparer).ToList();
        List<string> left;
        if (splitFiles.Count < openFiles.Count
            && openFiles.Skip(openFiles.Count - splitFiles.Count).SequenceEqual(splitFiles, comparer))
        {
            left = openFiles.Take(openFiles.Count - splitFiles.Count).Distinct(comparer).ToList();
        }
        else
        {
            // Not the expected shape (edited by hand): every right file is on the right only.
            var rightSet = new HashSet<string>(right, comparer);
            left = openFiles.Where(f => !rightSet.Contains(f)).Distinct(comparer).ToList();
        }

        if (left.Count == 0)
        {
            return (right.Count > 0 ? right : openFiles.Distinct(comparer).ToList(), new List<string>());
        }

        return (left, right);
    }
}
