using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Text.Json;

namespace Atoll.Core.Running;

/// <summary>A script of a package.json and what runs it.</summary>
/// <param name="Manager">npm, pnpm, yarn or bun: the one the project uses.</param>
/// <param name="Name">The script's name, e.g. "dev".</param>
/// <param name="Folder">The folder of its package.json.</param>
/// <param name="Package">For a package of a monorepo: its folder in the project ("packages/web"); null for the project's own.</param>
/// <param name="InstallFolder">Where the dependencies are installed from: the folder with the lock file, else the package's.</param>
public sealed record PackageScript(string Manager, string Name, string Folder, string? Package, string InstallFolder)
{
    /// <summary>js-debug follows npm, pnpm and yarn, which run on Node.js, into the program; bun is a runtime of its own.</summary>
    public bool RunsOnNode => Manager != "bun";
}

/// <summary>
/// The scripts of the project's package.json, and of its packages when it is a monorepo ("workspaces",
/// pnpm-workspace.yaml), as configurations for ▶. Only reads files; what the package manager does starts with the run.
/// </summary>
public static class PackageScripts
{
    /// <summary>Packages of a monorepo looked at: the list is for people, and it is read when the menu opens.</summary>
    private const int MaxPackages = 200;

    /// <summary>How deep "**" goes.</summary>
    private const int MaxDepth = 6;

    private static readonly string[] Managers = ["npm", "pnpm", "yarn", "bun"];

    private static readonly (string File, string Manager)[] LockFiles =
    [
        ("pnpm-lock.yaml", "pnpm"), ("yarn.lock", "yarn"), ("bun.lock", "bun"), ("bun.lockb", "bun"),
        ("package-lock.json", "npm"), ("npm-shrinkwrap.json", "npm"),
    ];

    public static List<RunConfiguration> Detect(string root)
    {
        var found = new List<RunConfiguration>();
        if (Read(root) is not { } project)
        {
            return found;
        }

        var (manager, installFolder) = ManagerOf(root, project);
        Add(found, project, root, null, manager, installFolder);
        foreach (var folder in PackageFolders(root, project))
        {
            if (Read(folder) is { } package)
            {
                Add(found, package, folder, Path.GetRelativePath(root, folder).Replace('\\', '/'), manager, installFolder);
            }
        }

        return found;
    }

    /// <summary>
    /// The package declares dependencies (or the monorepo it belongs to does), and nothing is installed: no node_modules
    /// and no Yarn Plug'n'Play file.
    /// </summary>
    public static bool NeedsInstall(PackageScript script)
    {
        var folders = new[] { script.Folder, script.InstallFolder }.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return !folders.Any(f => Directory.Exists(Path.Combine(f, "node_modules")) || File.Exists(Path.Combine(f, ".pnp.cjs")))
               && folders.Any(f => Read(f)?.HasDependencies == true);
    }

    /// <summary>What "Install" runs: the project's package manager in the folder with its lock file.</summary>
    public static RunPlan InstallPlan(PackageScript script)
    {
        var title = script.Manager + " install";
        return new RunPlan(title, [new RunStep(title, script.Manager, ["install"], script.InstallFolder)], new Dictionary<string, string>());
    }

    private static void Add(List<RunConfiguration> found, PackageFile file, string folder, string? package, string manager, string installFolder)
    {
        foreach (var name in Visible(file.Scripts))
        {
            found.Add(new RunConfiguration
            {
                Name = $"{manager}: {name}" + (package is null ? "" : $" ({package})"),
                Command = manager,
                Args = { "run", name },
                Cwd = folder,
                Script = new PackageScript(manager, name, folder, package, installFolder),
            });
        }
    }

    /// <summary>
    /// The scripts to show, in the file's order: "prebuild" and "postbuild" run by themselves around "build", so they are
    /// left out when it is there. A name that starts with "-" would be read as an option.
    /// </summary>
    internal static IEnumerable<string> Visible(IReadOnlyList<string> scripts)
    {
        var all = scripts.ToHashSet(StringComparer.Ordinal);
        bool Accompanies(string name, string prefix) => name.StartsWith(prefix, StringComparison.Ordinal) && all.Contains(name[prefix.Length..]);
        return scripts.Where(s => s.Trim().Length > 0 && s[0] != '-' && !Accompanies(s, "pre") && !Accompanies(s, "post"));
    }

    /// <summary>
    /// The package manager: "packageManager" of package.json, else the lock file — here or above, for a package of a
    /// monorepo opened by itself (up to the repository's folder) — else npm.
    /// </summary>
    private static (string Manager, string InstallFolder) ManagerOf(string root, PackageFile project)
    {
        var folder = Path.GetFullPath(root);
        for (var current = folder; current is not null; current = Path.GetDirectoryName(current))
        {
            var package = current == folder ? project : Read(current);
            if (current != folder && package?.Workspaces is not { Count: > 0 } && !File.Exists(Path.Combine(current, "pnpm-workspace.yaml")))
            {
                // Only a monorepo's folder counts: a forgotten lock file above the project says nothing about it.
                if (IsRepository(current))
                {
                    break;
                }

                continue;
            }

            var named = package?.Manager;
            if (named is not null)
            {
                return (named, current);
            }

            foreach (var (file, manager) in LockFiles)
            {
                if (File.Exists(Path.Combine(current, file)))
                {
                    return (manager, current);
                }
            }

            if (IsRepository(current))
            {
                break;
            }
        }

        return ("npm", folder);
    }

    private static bool IsRepository(string folder)
    {
        var git = Path.Combine(folder, ".git");
        return Directory.Exists(git) || File.Exists(git); // a file: a worktree or a submodule
    }

    private sealed record PackageFile(IReadOnlyList<string> Scripts, string? Manager, IReadOnlyList<string> Workspaces, bool HasDependencies);

    /// <summary>The folder's package.json, or null when there is none or it cannot be read (npm itself says why on a run).</summary>
    private static PackageFile? Read(string folder)
    {
        var path = Path.Combine(folder, "package.json");
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var scripts = root.TryGetProperty("scripts", out var s) && s.ValueKind == JsonValueKind.Object
                ? s.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).Select(p => p.Name).Distinct(StringComparer.Ordinal).ToList()
                : [];
            // "pnpm@9.1.0+sha512.…": only the known names, as it becomes a command.
            var manager = root.TryGetProperty("packageManager", out var m) && m.ValueKind == JsonValueKind.String
                ? Managers.FirstOrDefault(known => known == m.GetString()!.Split('@')[0].Trim())
                : null;
            var workspaces = root.TryGetProperty("workspaces", out var w) ? w : default;
            if (workspaces.ValueKind == JsonValueKind.Object)
            {
                workspaces = workspaces.TryGetProperty("packages", out var packages) ? packages : default;
            }

            var patterns = workspaces.ValueKind == JsonValueKind.Array
                ? workspaces.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()!).ToList()
                : [];
            var dependencies = new[] { "dependencies", "devDependencies", "optionalDependencies" }
                .Any(key => root.TryGetProperty(key, out var d) && d.ValueKind == JsonValueKind.Object && d.EnumerateObject().Any());
            return new PackageFile(scripts, manager, patterns, dependencies);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IEnumerable<string> PackageFolders(string root, PackageFile project)
    {
        var patterns = PnpmPatterns(root) ?? project.Workspaces;
        if (patterns.Count == 0)
        {
            return [];
        }

        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pattern in patterns.Where(p => !p.StartsWith('!')))
        {
            Walk(root, Segments(pattern), 0, found);
        }

        var excluded = patterns.Where(p => p.StartsWith('!')).Select(p => Segments(p[1..])).ToList();
        return found.Where(f => !excluded.Any(e => Matches(Path.GetRelativePath(root, f).Split('\\', '/'), e))).ToList();
    }

    /// <summary>"packages:" of pnpm-workspace.yaml: a list of strings, all this file's part needs of YAML. Null: no such file.</summary>
    private static List<string>? PnpmPatterns(string root)
    {
        string[] lines;
        try
        {
            var path = Path.Combine(root, "pnpm-workspace.yaml");
            if (!File.Exists(path))
            {
                return null;
            }

            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var patterns = new List<string>();
        var inside = false;
        foreach (var line in lines)
        {
            var text = line.Trim();
            if (text.Length == 0 || text[0] == '#')
            {
                continue;
            }

            if (inside && text[0] == '-')
            {
                patterns.Add(Scalar(text[1..]));
                continue;
            }

            inside = false;
            if (line.StartsWith("packages:", StringComparison.Ordinal))
            {
                inside = true;
                var rest = text["packages:".Length..].Trim();
                if (rest.StartsWith('[') && rest.IndexOf(']') is var end and > 0)
                {
                    patterns.AddRange(rest[1..end].Split(',').Select(Scalar));
                }
            }
        }

        patterns.RemoveAll(p => p.Length == 0);
        return patterns;
    }

    private static string Scalar(string text)
    {
        text = text.Trim();
        if (text.Length > 1 && text[0] is '"' or '\'' && text.IndexOf(text[0], 1) is var end and > 0)
        {
            return text[1..end];
        }

        var comment = text.IndexOf(" #", StringComparison.Ordinal);
        return comment < 0 ? text : text[..comment].TrimEnd();
    }

    private static string[] Segments(string pattern) =>
        pattern.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Where(s => s != ".").ToArray();

    /// <summary>Folders with a package.json that match the pattern; never outside the project, in node_modules or through a link.</summary>
    private static void Walk(string folder, ReadOnlySpan<string> pattern, int depth, SortedSet<string> found)
    {
        if (found.Count >= MaxPackages)
        {
            return;
        }

        if (pattern.Length == 0)
        {
            if (depth > 0 && File.Exists(Path.Combine(folder, "package.json")))
            {
                found.Add(folder);
            }

            return;
        }

        var segment = pattern[0];
        if (segment == ".." || segment.Contains(':'))
        {
            return;
        }

        if (segment == "**")
        {
            Walk(folder, pattern[1..], depth, found);
            if (depth >= MaxDepth)
            {
                return;
            }
        }

        foreach (var child in Folders(folder))
        {
            if (segment == "**")
            {
                Walk(child, pattern, depth + 1, found);
            }
            else if (FileSystemName.MatchesSimpleExpression(segment, Path.GetFileName(child)))
            {
                Walk(child, pattern[1..], depth + 1, found);
            }
        }
    }

    private static List<string> Folders(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateDirectories()
                .Where(d => d.Name is not ("node_modules" or ".git") && !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .Select(d => d.FullName)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool Matches(ReadOnlySpan<string> path, ReadOnlySpan<string> pattern)
    {
        if (pattern.Length == 0)
        {
            return path.Length == 0;
        }

        if (pattern[0] == "**")
        {
            return Matches(path, pattern[1..]) || (path.Length > 0 && Matches(path[1..], pattern));
        }

        return path.Length > 0 && FileSystemName.MatchesSimpleExpression(pattern[0], path[0]) && Matches(path[1..], pattern[1..]);
    }
}
