using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using Atoll.Core.Localization;

namespace Atoll.Core.Running;

/// <summary>One program to start: what, with which arguments, where. Placeholders are already filled in.</summary>
public sealed record RunStep(string Title, string Program, IReadOnlyList<string> Arguments, string WorkingDirectory);

/// <summary>
/// What ▶ runs: steps one after another (build, then run) in one terminal tab; the next step starts only
/// when the previous one succeeded. <see cref="Environment"/> applies to all steps.
/// </summary>
public sealed record RunPlan(string Name, IReadOnlyList<RunStep> Steps, IReadOnlyDictionary<string, string> Environment)
{
    /// <summary>
    /// A batch file the script calls first, in the same cmd, to set up the environment for all steps —
    /// MSVC's vcvarsall.bat with the architecture — or null.
    /// </summary>
    public RunSetup? Setup { get; init; }

    /// <summary>The strongest compiler need of its steps (see <see cref="RunCompiler"/>).</summary>
    public RunCompiler Compiler { get; init; }

    /// <summary>The folder the tab starts in: the first step's.</summary>
    public string WorkingDirectory => Steps.Count > 0 ? Steps[0].WorkingDirectory : System.Environment.CurrentDirectory;
}

/// <summary>A batch file that prepares the environment (vcvarsall.bat x64) and what to say when it fails.</summary>
public sealed record RunSetup(string Batch, IReadOnlyList<string> Arguments, string Title);

/// <summary>A command of a runner or a configuration: program and arguments with placeholders.</summary>
public class RunCommand
{
    public string Command { get; set; } = "";

    public List<string> Args { get; set; } = new();

    /// <summary>Where it runs; empty: the file's folder for a runner, the project folder for a configuration.</summary>
    public string? Cwd { get; set; }
}

/// <summary>
/// How a language plugin runs a file of its language ("contributes.runners" in plugin.json), e.g.
/// python ${file}. With <see cref="Build"/>, that command runs first (compile) and the run only when it succeeded.
/// </summary>
public sealed class RunnerContribution
{
    /// <summary>The language id of the files it runs, e.g. "python".</summary>
    public string Language { get; set; } = "";

    /// <summary>What ▶ shows, e.g. "Python". Empty: the language's name.</summary>
    public string Name { get; set; } = "";

    public string Command { get; set; } = "";

    public List<string> Args { get; set; } = new();

    public string? Cwd { get; set; }

    /// <summary>A step before the run (a compiler), or null.</summary>
    public RunCommand? Build { get; set; }

    /// <summary>
    /// The build step for each C/C++ compiler ("llvm-mingw", "msvc"): the IDE takes the one for the chosen
    /// compiler (see <see cref="Toolchain.CppCompilers"/>), and for MSVC first sets up its environment.
    /// Instead of <see cref="Build"/>.
    /// </summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)] // keeps the case-insensitive dictionary
    public Dictionary<string, RunCommand> Compilers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public string PluginId { get; set; } = "";

    /// <summary>The build step depends on the C/C++ compiler.</summary>
    [JsonIgnore]
    public bool NeedsCompiler => Compilers.Count > 0;

    public bool IsValid => Language.Length > 0 && Command.Length > 0 && (Build is null || Build.Command.Length > 0)
                           && Compilers.Values.All(c => c.Command.Length > 0);
}

/// <summary>A configuration from the project's .ide/run.json.</summary>
public sealed class RunConfiguration
{
    public string Name { get; set; } = "";

    public string Command { get; set; } = "";

    public List<string> Args { get; set; } = new();

    /// <summary>Where it runs; empty: the project folder.</summary>
    public string? Cwd { get; set; }

    /// <summary>Environment variables for the run (placeholders allowed).</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)] // keeps the case-insensitive dictionary
    public Dictionary<string, string> Env { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The name of a configuration to run first (a build); this one starts only when it succeeded.</summary>
    public string? Before { get; set; }

    /// <summary>Which C/C++ compiler environment it needs (set for the configurations the IDE finds itself).</summary>
    [JsonIgnore]
    public RunCompiler Compiler { get; set; }

    /// <summary>Found by the IDE in the project (CMake, a solution), not written in run.json.</summary>
    [JsonIgnore]
    public bool IsBuiltIn { get; set; }

    /// <summary>The script of a package.json it runs (found by the IDE), or null.</summary>
    [JsonIgnore]
    public PackageScript? Script { get; set; }
}

/// <summary>What a configuration needs from the C/C++ compilers.</summary>
public enum RunCompiler
{
    None,
    /// <summary>The default compiler (the user's choice): for MSVC, its environment first.</summary>
    Default,
    /// <summary>Microsoft's compiler, whatever the choice (Visual Studio solutions with C++ projects).</summary>
    Msvc,
    /// <summary>A CMake preset names its compiler: MSVC's environment when MSVC is installed, so a preset that uses cl finds it.</summary>
    Preset,
}

/// <summary>The contents of .ide/run.json.</summary>
public sealed class RunFile
{
    public List<RunConfiguration> Configurations { get; set; } = new();
}

/// <summary>What the placeholders in commands stand for.</summary>
/// <param name="File">The file ▶ was pressed on, or null (a configuration that does not need one).</param>
/// <param name="WorkspaceFolder">The open project folder, or null.</param>
public sealed record RunContext(string? File, string? WorkspaceFolder, Func<string, string?>? GetEnvironment = null)
{
    /// <summary>${prepared}: what a debugger's preparation printed (the program it built).</summary>
    public string? Prepared { get; init; }
}

/// <summary>
/// Placeholders in run commands, as in VS Code's tasks: ${file}, ${fileDirname}, ${fileBasename},
/// ${fileBasenameNoExtension}, ${fileExtname}, ${workspaceFolder}, ${env:NAME}; ${nearest:*.csproj} — the nearest
/// file matching the pattern in the file's folder or above it (not above the project folder), or the file itself
/// when there is none; ${prepared} — see <see cref="RunContext.Prepared"/>. An unknown placeholder,
/// or a file placeholder without a file, is an error, not an empty string.
/// </summary>
public static class RunVariables
{
    /// <param name="keepUnknown">Leave a placeholder the IDE does not know as it is (a debug configuration's ${port} is
    /// the adapter's to fill in, as VS Code leaves it); otherwise it is an error.</param>
    public static string Expand(string text, RunContext context, bool keepUnknown = false)
    {
        var result = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var start = text.IndexOf("${", i, StringComparison.Ordinal);
            if (start < 0)
            {
                result.Append(text, i, text.Length - i);
                break;
            }

            var end = text.IndexOf('}', start + 2);
            if (end < 0)
            {
                throw new RunException(L.T("run.var.unclosed", "an unclosed variable in “{0}”", text));
            }

            result.Append(text, i, start - i);
            var name = text[(start + 2)..end];
            result.Append(keepUnknown && !IsKnown(name) ? text[start..(end + 1)] : Value(name, context));
            i = end + 1;
        }

        return result.ToString();
    }

    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "prepared", "workspaceFolder", "file", "fileDirname", "fileBasename", "fileBasenameNoExtension", "fileExtname", "relativeFile",
    };

    private static bool IsKnown(string name) =>
        Names.Contains(name) || name.StartsWith("env:", StringComparison.Ordinal) || name.StartsWith("nearest:", StringComparison.Ordinal);

    private static string Value(string name, RunContext context)
    {
        if (name.StartsWith("env:", StringComparison.Ordinal))
        {
            return (context.GetEnvironment ?? Environment.GetEnvironmentVariable)(name[4..]) ?? "";
        }

        if (name == "prepared")
        {
            return context.Prepared ?? throw new RunException(L.T("run.var.noPrepared", "${prepared}: nothing was prepared — the debugger has no preparation steps"));
        }

        if (name.StartsWith("nearest:", StringComparison.Ordinal))
        {
            return Nearest(name[8..], context.File ?? throw new RunException(L.T("run.var.noFile", "${{{0}}}: no file — open the file to run", name)), context.WorkspaceFolder);
        }

        if (name == "workspaceFolder")
        {
            return context.WorkspaceFolder ?? throw new RunException(L.T("run.var.noFolder", "${workspaceFolder}: no project folder is open"));
        }

        var file = context.File;
        string Need() => file ?? throw new RunException(L.T("run.var.noFile", "${{{0}}}: no file — open the file to run", name));
        return name switch
        {
            "file" => Need(),
            "fileDirname" => Path.GetDirectoryName(Need()) ?? "",
            "fileBasename" => Path.GetFileName(Need()),
            "fileBasenameNoExtension" => Path.GetFileNameWithoutExtension(Need()),
            "fileExtname" => Path.GetExtension(Need()),
            "relativeFile" => context.WorkspaceFolder is { } root ? Path.GetRelativePath(root, Need()) : Need(),
            _ => throw new RunException(L.T("run.var.unknown", "unknown variable ${{{0}}}", name)),
        };
    }

    /// <summary>The nearest file matching <paramref name="pattern"/> from the file's folder up to the project folder; the file itself when none.</summary>
    private static string Nearest(string pattern, string file, string? workspaceFolder)
    {
        var root = workspaceFolder is null ? null : Path.GetFullPath(workspaceFolder).TrimEnd('\\', '/');
        for (var folder = Path.GetDirectoryName(Path.GetFullPath(file)); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            var found = Directory.EnumerateFiles(folder, pattern).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (found is not null)
            {
                return found;
            }

            if (root is null || string.Equals(folder.TrimEnd('\\', '/'), root, StringComparison.OrdinalIgnoreCase))
            {
                break; // not above the project folder (without one: only the file's own folder)
            }
        }

        return file;
    }
}

/// <summary>A run that cannot be prepared: the message is for the user.</summary>
public sealed class RunException(string message) : Exception(message);
