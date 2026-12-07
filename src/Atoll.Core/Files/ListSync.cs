using System.Collections.Generic;

namespace Atoll.Core.Files;

/// <summary>
/// Turns a list into another one with few removes and inserts, so a bound list view keeps its scroll
/// position, selection and row objects. Items are compared by reference; the items kept must be in the
/// same order in both lists (true for the file tree: rows are always sorted the same way).
/// </summary>
public static class ListSync
{
    public static void Apply<T>(IList<T> current, IReadOnlyList<T> target) where T : class
    {
        var keep = new HashSet<T>(target, ReferenceEqualityComparer.Instance);
        for (var i = current.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(current[i]))
            {
                current.RemoveAt(i);
            }
        }

        for (var i = 0; i < target.Count; i++)
        {
            if (i >= current.Count || !ReferenceEquals(current[i], target[i]))
            {
                current.Insert(i, target[i]);
            }
        }
    }
}
