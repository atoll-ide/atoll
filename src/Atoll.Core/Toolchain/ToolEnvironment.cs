using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Atoll.Core.Toolchain;

/// <summary>
/// Puts the IDE's own tools into the environment of the IDE's process, which every process it starts
/// inherits (terminals, language servers, extensions, git, runs); the system's and the user's
/// environment are never changed. PATH becomes the tools' folders followed by the PATH the IDE was
/// started with; the tools' variables are set, and a variable of a removed tool gets its value back.
/// </summary>
public static class ToolEnvironment
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, string?> Originals = new(StringComparer.OrdinalIgnoreCase);
    private static string? _originalPath;
    private static IReadOnlyList<InstalledTool> _applied = Array.Empty<InstalledTool>();

    /// <summary>PATH as it was when the IDE started, without the IDE's tools: for looking at what the machine has.</summary>
    public static string OriginalPath
    {
        get
        {
            lock (Gate)
            {
                return _originalPath ?? Environment.GetEnvironmentVariable("PATH") ?? "";
            }
        }
    }

    /// <summary>The tools now in the environment.</summary>
    public static IReadOnlyList<InstalledTool> Applied
    {
        get
        {
            lock (Gate)
            {
                return _applied;
            }
        }
    }

    /// <summary>Makes <paramref name="tools"/> (and only them) visible to the processes the IDE starts from now on.</summary>
    public static void Apply(IReadOnlyList<InstalledTool> tools)
    {
        lock (Gate)
        {
            _originalPath ??= Environment.GetEnvironmentVariable("PATH") ?? "";
            var changes = Compose(tools, _originalPath, name =>
            {
                if (!Originals.ContainsKey(name))
                {
                    Originals[name] = Environment.GetEnvironmentVariable(name);
                }

                return Originals[name];
            }, Originals.Keys.ToList());

            foreach (var (name, value) in changes)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            _applied = tools.ToList();
        }
    }

    /// <summary>
    /// The variables to set for <paramref name="tools"/>: PATH (tool folders first, no repeats) and the
    /// tools' own variables; a variable in <paramref name="touchedBefore"/> that no tool sets any more
    /// gets its original value (null: removed). When two tools set the same variable, the first one wins.
    /// </summary>
    public static Dictionary<string, string?> Compose(IReadOnlyList<InstalledTool> tools, string originalPath,
        Func<string, string?> original, IEnumerable<string> touchedBefore)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var tool in tools)
        {
            foreach (var (name, value) in tool.Env)
            {
                if (!result.ContainsKey(name))
                {
                    original(name); // remember the value before the first change
                    result[name] = value;
                }
            }
        }

        foreach (var name in touchedBefore)
        {
            if (!result.ContainsKey(name))
            {
                result[name] = original(name);
            }
        }

        result["PATH"] = JoinPath(tools.SelectMany(t => t.PathFolders), originalPath);
        return result;
    }

    /// <summary>Folders before the original PATH; a folder already in front is not repeated.</summary>
    public static string JoinPath(IEnumerable<string> folders, string originalPath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var front = folders.Where(f => f.Length > 0 && seen.Add(f.TrimEnd('\\', '/'))).ToList();
        if (front.Count == 0)
        {
            return originalPath;
        }

        return originalPath.Length == 0
            ? string.Join(Path.PathSeparator, front)
            : string.Join(Path.PathSeparator, front) + Path.PathSeparator + originalPath;
    }
}
