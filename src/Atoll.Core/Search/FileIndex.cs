using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Atoll.Core.Files;

namespace Atoll.Core.Search;

/// <summary>List of all files in a folder for "go to file". Skips the same folders as the tree.</summary>
public static class FileIndex
{
    /// <summary>Upper limit so a huge folder (e.g. a whole drive) cannot hang the IDE.</summary>
    public const int MaxFiles = 100_000;

    public static List<string> Build(string root, CancellationToken cancellationToken = default)
    {
        var result = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();

            try
            {
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    if (DirectoryReader.IgnoredFiles.Contains(Path.GetFileName(file)))
                    {
                        continue;
                    }

                    result.Add(file);
                    if (result.Count >= MaxFiles)
                    {
                        return result;
                    }
                }

                foreach (var sub in Directory.EnumerateDirectories(directory))
                {
                    if (DirectoryReader.IgnoredDirectories.Contains(Path.GetFileName(sub)))
                    {
                        continue;
                    }

                    // Skip junctions and symlinks: they can point back up and loop forever.
                    if (new DirectoryInfo(sub).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        continue;
                    }

                    pending.Push(sub);
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                // No access to this folder: skip it, keep the rest.
            }
        }

        return result;
    }
}
