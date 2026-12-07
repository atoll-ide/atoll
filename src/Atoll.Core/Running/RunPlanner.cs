using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Atoll.Core.Localization;

namespace Atoll.Core.Running;

/// <summary>
/// Turns what ▶ shows into steps: the current file by its language's runner, or a configuration of
/// .ide/run.json with the configurations it needs first.
/// </summary>
public static class RunPlanner
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>The project's configurations file.</summary>
    public static string RunFilePath(string workspaceFolder) => Path.Combine(workspaceFolder, ".ide", "run.json");

    /// <summary>Reads .ide/run.json: no file is an empty list; a broken one throws <see cref="RunException"/> with where.</summary>
    public static RunFile Load(string workspaceFolder)
    {
        var path = RunFilePath(workspaceFolder);
        if (!File.Exists(path))
        {
            return new RunFile();
        }

        try
        {
            var file = JsonSerializer.Deserialize<RunFile>(File.ReadAllText(path), JsonOptions) ?? new RunFile();
            file.Configurations.RemoveAll(c => c.Name.Trim().Length == 0 || c.Command.Trim().Length == 0);
            return file;
        }
        catch (JsonException ex)
        {
            var where = ex.LineNumber is { } line ? L.T("run.jsonLine", ", line {0}", line + 1) : "";
            throw new RunException($".ide/run.json{where}: {ex.Message.Split('.')[0]}");
        }
    }

    /// <summary>
    /// The text "Изменить конфигурации…" puts into a new .ide/run.json: one example the user changes.
    /// </summary>
    public static string Template(string? currentFile)
    {
        var example = currentFile is null ? "app.py" : Path.GetFileName(currentFile);
        return
            "{\n" +
            "  // Configurations for ▶ (F5). Placeholders: ${file}, ${fileDirname}, ${fileBasename},\n" +
            "  // ${fileBasenameNoExtension}, ${workspaceFolder}, ${env:NAME}.\n" +
            "  // \"before\": the name of a configuration to run first (a build); this one starts when it succeeded.\n" +
            "  \"configurations\": [\n" +
            "    {\n" +
            $"      \"name\": \"Run {example}\",\n" +
            "      \"command\": \"python\",\n" +
            $"      \"args\": [ \"${{workspaceFolder}}/{example}\" ],\n" +
            "      \"cwd\": \"${workspaceFolder}\",\n" +
            "      \"env\": {}\n" +
            "    }\n" +
            "  ]\n" +
            "}\n";
    }

    /// <summary>The runner of a language, or null when no enabled plugin can run it.</summary>
    public static RunnerContribution? RunnerFor(string languageId, IEnumerable<RunnerContribution> runners) =>
        runners.FirstOrDefault(r => r.IsValid && string.Equals(r.Language, languageId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Runs the file by the runner of its language. Null when no enabled plugin can run that language.
    /// <paramref name="compiler"/>: the C/C++ compiler for a runner that builds per compiler (null: none
    /// is installed — then such a runner throws <see cref="RunException"/>).
    /// </summary>
    public static RunPlan? ForFile(string file, string languageId, IEnumerable<RunnerContribution> runners, RunContext context,
        string? compiler = null)
    {
        var runner = RunnerFor(languageId, runners);
        if (runner is null)
        {
            return null;
        }

        var fileContext = context with { File = file };
        var folder = Path.GetDirectoryName(file) ?? context.WorkspaceFolder ?? Environment.CurrentDirectory;
        var steps = new List<RunStep>();
        var build = runner.Build;
        if (runner.NeedsCompiler)
        {
            if (compiler is null)
            {
                throw new RunException(L.T("run.noCompiler", "no C/C++ compiler — install one in Settings → Tools → C++"));
            }

            build = runner.Compilers.TryGetValue(compiler, out var forCompiler)
                ? forCompiler
                : throw new RunException(L.T("run.compilerUnsupported", "the plugin cannot build this file with the compiler “{0}”", compiler));
        }

        if (build is not null)
        {
            steps.Add(Step(L.T("run.buildStep", "Build"), build.Command, build.Args, build.Cwd, folder, fileContext));
        }

        steps.Add(Step(Path.GetFileName(file), runner.Command, runner.Args, runner.Cwd, folder, fileContext));
        return new RunPlan(Path.GetFileName(file), steps, new Dictionary<string, string>());
    }

    /// <summary>A configuration with its "before" chain, first one first. A loop or a missing name throws.</summary>
    public static RunPlan ForConfiguration(RunFile file, string name, RunContext context)
    {
        var chain = new List<RunConfiguration>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = Find(file, name);
        while (current is not null)
        {
            if (!seen.Add(current.Name))
            {
                throw new RunException(L.T("run.beforeCycle", "“before” forms a circle: {0}", string.Join(" → ", chain.Select(c => c.Name).Append(current.Name))));
            }

            chain.Insert(0, current);
            current = current.Before is { Length: > 0 } before ? Find(file, before) : null;
        }

        var folder = context.WorkspaceFolder ?? (context.File is { } f ? Path.GetDirectoryName(f) : null) ?? Environment.CurrentDirectory;
        var steps = chain.Select(c => Step(c.Name, c.Command, c.Args, c.Cwd, folder, context)).ToList();
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var configuration in chain)
        {
            foreach (var (key, value) in configuration.Env)
            {
                environment[key] = RunVariables.Expand(value, context);
            }
        }

        return new RunPlan(chain[^1].Name, steps, environment) { Compiler = chain.Max(c => c.Compiler) };
    }

    /// <summary>The IDE's own configurations first, then run.json's; a run.json one with the same name replaces the IDE's.</summary>
    public static RunFile Merge(IEnumerable<RunConfiguration> builtIn, RunFile user)
    {
        var merged = new RunFile();
        merged.Configurations.AddRange(builtIn.Where(b => !user.Configurations.Any(u => string.Equals(u.Name, b.Name, StringComparison.OrdinalIgnoreCase))));
        merged.Configurations.AddRange(user.Configurations);
        return merged;
    }

    private static RunConfiguration Find(RunFile file, string name) =>
        file.Configurations.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new RunException(L.T("run.noConfiguration", ".ide/run.json has no configuration “{0}”", name));

    private static RunStep Step(string title, string command, IEnumerable<string> args, string? cwd, string defaultFolder, RunContext context)
    {
        var folder = string.IsNullOrWhiteSpace(cwd) ? defaultFolder : RunVariables.Expand(cwd, context);
        if (context.WorkspaceFolder is { } root && !Path.IsPathRooted(folder))
        {
            folder = Path.GetFullPath(Path.Combine(root, folder));
        }

        return new RunStep(title, RunVariables.Expand(command, context), args.Select(a => RunVariables.Expand(a, context)).ToList(), folder);
    }
}

/// <summary>
/// The steps as a cmd.exe script (written to a temporary .cmd and run in a terminal tab): each step runs
/// with its folder, a failing step stops the script with its exit code. Every word is quoted, so cmd's
/// special characters (&amp; | &lt; &gt; ^) are plain text; % is doubled, as a .cmd file expands it.
/// A batch program (npm.cmd, composer.cmd) runs through "call" — without it the script would not come
/// back after it — and "call" expands % once more, so there it is written four times.
/// </summary>
public static class RunScript
{
    /// <param name="isBatch">Whether a program is a .cmd/.bat (a bare name is looked up on PATH by the caller); default: by its extension.</param>
    public static string Compose(RunPlan plan, Func<string, bool>? isBatch = null)
    {
        isBatch ??= IsBatchFile;
        var script = new StringBuilder();
        script.AppendLine("@echo off");
        script.AppendLine("chcp 65001 >nul"); // programs that write bytes (C's printf) print UTF-8 text correctly
        if (plan.Setup is { } setup)
        {
            // vcvarsall prints a banner and may change the folder: quiet, and the steps cd themselves.
            script.AppendLine("call " + string.Join(" ", new[] { setup.Batch }.Concat(setup.Arguments).Select(w => Quote(w, called: true))) + " >nul");
            script.AppendLine($"if errorlevel 1 (echo {EscapeEcho(L.T("run.setupFailed", "{0}: could not prepare the environment", setup.Title))}& exit /b 1)");
        }

        foreach (var (key, value) in plan.Environment)
        {
            script.AppendLine($"set \"{Escape(key)}={Escape(value)}\"");
        }

        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            script.AppendLine($"cd /d {Quote(step.WorkingDirectory)}");
            var batch = isBatch(step.Program);
            var words = new[] { step.Program }.Concat(step.Arguments).Select(w => Quote(w, called: batch));
            script.AppendLine((batch ? "call " : "") + string.Join(" ", words));
            if (i < plan.Steps.Count - 1)
            {
                script.AppendLine("if errorlevel 1 exit /b %errorlevel%");
            }
        }

        script.AppendLine("exit /b %errorlevel%");
        return script.ToString();
    }

    public static bool IsBatchFile(string program) =>
        program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || program.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    /// <summary>Characters that make a word need quotes: blanks, quotes and what cmd.exe treats specially.</summary>
    private const string NeedsQuotes = " \t\"&|<>^(),;=%!";

    /// <summary>
    /// A word as the program reads it back (Windows argv rules), with % doubled for the .cmd file (four
    /// times after "call"). Plain words stay as they are: cmd does not take a switch in quotes ("/c").
    /// </summary>
    public static string Quote(string word, bool called = false)
    {
        if (word.Length > 0 && word.IndexOfAny(NeedsQuotes.ToCharArray()) < 0)
        {
            return word;
        }

        var quoted = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in word)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                quoted.Append('\\', backslashes * 2 + 1).Append('"');
            }
            else
            {
                quoted.Append('\\', backslashes).Append(c);
            }

            backslashes = 0;
        }

        quoted.Append('\\', backslashes * 2).Append('"');
        return called ? quoted.ToString().Replace("%", "%%%%", StringComparison.Ordinal) : Escape(quoted.ToString());
    }

    private static string Escape(string text) => text.Replace("%", "%%", StringComparison.Ordinal);

    /// <summary>Text for "echo" inside parentheses: cmd's special characters escaped with ^.</summary>
    private static string EscapeEcho(string text)
    {
        var escaped = new StringBuilder();
        foreach (var c in text)
        {
            if ("^&|<>()".Contains(c))
            {
                escaped.Append('^');
            }

            escaped.Append(c == '%' ? "%%" : c.ToString());
        }

        return escaped.ToString();
    }
}
