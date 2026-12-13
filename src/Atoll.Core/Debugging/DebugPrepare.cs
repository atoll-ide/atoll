using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;
using Atoll.Core.Running;

namespace Atoll.Core.Debugging;

/// <summary>
/// The steps a debugger needs before it starts (<see cref="DebuggerContribution.Prepare"/>), e.g. build a C#
/// project and ask for the program it made: each step runs in turn, its output goes to <c>output</c> as it
/// comes, a non-zero exit stops it; the last line the last step prints is <c>${prepared}</c>.
/// </summary>
public static class DebugPrepare
{
    /// <summary>True when a configuration asks for the prepared program (some string in it holds ${prepared}).</summary>
    public static bool IsNeeded(System.Text.Json.Nodes.JsonObject configuration) =>
        configuration.ToJsonString().Contains("${prepared}", StringComparison.Ordinal);

    public static async Task<string> RunAsync(IReadOnlyList<RunCommand> steps, RunContext context, string defaultDirectory,
        Action<string> output, CancellationToken cancellationToken = default)
    {
        string? last = null;
        foreach (var step in steps)
        {
            var arguments = step.Args.Select(a => RunVariables.Expand(a, context)).ToList();
            var directory = step.Cwd is { Length: > 0 } cwd ? RunVariables.Expand(cwd, context) : defaultDirectory;
            var info = new ProcessStartInfo(RunVariables.Expand(step.Command, context))
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
            };
            foreach (var argument in arguments)
            {
                info.ArgumentList.Add(argument);
            }

            last = null;
            using var process = new Process { StartInfo = info };
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is { } line)
                {
                    output(line);
                    if (line.Trim().Length > 0)
                    {
                        last = line.Trim();
                    }
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is { } line)
                {
                    output(line);
                }
            };

            var title = $"{step.Command} {string.Join(' ', arguments)}";
            output("> " + title);
            try
            {
                process.Start();
            }
            catch (Win32Exception ex)
            {
                throw new RunException(L.T("debug.prepare.notFound", "could not start “{0}”: {1}", step.Command, ex.Message));
            }

            Rpc.ChildProcessJob.Add(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw;
            }

            process.WaitForExit(); // the last lines of output
            if (process.ExitCode != 0)
            {
                throw new RunException(L.T("debug.prepare.failed", "“{0}” ended with code {1} — the output is in the Debug panel's console", title, process.ExitCode));
            }
        }

        return last ?? throw new RunException(L.T("debug.prepare.noProgram", "the preparation printed no program to debug"));
    }
}
