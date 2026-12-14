using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;

namespace Atoll.Core.Debugging;

/// <summary>
/// Something a debugger needs from the machine, checked before it starts ("checks" of a debugger in plugin.json):
/// a command runs, and its output must hold <see cref="Expect"/>; otherwise debugging does not start and the user
/// reads <see cref="Message"/>. E.g. PHP: "php -m" must list Xdebug, or nothing would ever stop.
/// </summary>
public sealed class DebugCheck
{
    /// <summary>Names the check in translation keys: plugin.&lt;plugin&gt;.debugger.&lt;type&gt;.check.&lt;id&gt;.message.</summary>
    public string Id { get; set; } = "";

    /// <summary>Only for configurations that have this key (e.g. "program": a script the adapter starts); empty: always.</summary>
    public string When { get; set; } = "";

    /// <summary>
    /// The program; ${config:key} is a string of the configuration, ${config:key:fallback} with a fallback when it
    /// has none (e.g. ${config:runtimeExecutable:php}).
    /// </summary>
    public string Command { get; set; } = "";

    /// <summary>Its arguments; an argument that is just ${config:key} of an array becomes all its items.</summary>
    public List<string> Args { get; set; } = new();

    /// <summary>Text the output (stdout and stderr) must contain, case ignored.</summary>
    public string Expect { get; set; } = "";

    /// <summary>What the user reads when it is missing.</summary>
    public string Message { get; set; } = "";

    public bool AppliesTo(JsonObject configuration) => When.Length == 0 || configuration.ContainsKey(When);

    /// <summary>The command line of the check for <paramref name="configuration"/> (already expanded).</summary>
    public (string Program, List<string> Arguments) CommandFor(JsonObject configuration)
    {
        var arguments = new List<string>();
        foreach (var arg in Args)
        {
            if (WholeConfigReference(arg) is { } key && configuration[key] is JsonArray items)
            {
                arguments.AddRange(items.Select(i => i?.ToString() ?? "").Where(i => i.Length > 0));
            }
            else if (WholeConfigReference(arg) is { } missing && configuration[missing] is null)
            {
                // an optional array the configuration does not have: nothing
            }
            else
            {
                arguments.Add(Fill(arg, configuration));
            }
        }

        return (Fill(Command, configuration), arguments);
    }

    /// <summary>Runs the checks that apply; null when all pass, else the message of the first that fails.</summary>
    public static async Task<string?> FirstFailureAsync(IEnumerable<DebugCheck> checks, JsonObject configuration, string workingDirectory,
        CancellationToken cancellationToken = default)
    {
        foreach (var check in checks.Where(c => c.AppliesTo(configuration)))
        {
            var (program, arguments) = check.CommandFor(configuration);
            var info = new ProcessStartInfo(program)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var argument in arguments)
            {
                info.ArgumentList.Add(argument);
            }

            // The configuration's variables, as the program gets them from the adapter (PHPRC or PHP_INI_SCAN_DIR may
            // be what loads Xdebug); null removes one.
            if (configuration["env"] is JsonObject env)
            {
                foreach (var (name, value) in env)
                {
                    if (value is null)
                    {
                        info.Environment.Remove(name);
                    }
                    else if (value is JsonValue text && text.TryGetValue<string>(out var s))
                    {
                        info.Environment[name] = s;
                    }
                }
            }

            string output;
            try
            {
                using var process = Process.Start(info)!;
                Rpc.ChildProcessJob.Add(process);
                var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(TimeSpan.FromSeconds(20));
                try
                {
                    await process.WaitForExitAsync(limit.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                }

                output = await stdout + "\n" + await stderr;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                // InvalidOperationException: no program at all (a ${config:key} without a value or a fallback).
                return L.T("debug.check.notStarted", "could not start “{0}”: {1}", program, ex.Message) + " — " + check.Message;
            }

            if (!output.Contains(check.Expect, StringComparison.OrdinalIgnoreCase))
            {
                return check.Message;
            }
        }

        return null;
    }

    private static string? WholeConfigReference(string arg) =>
        arg.StartsWith("${config:", StringComparison.Ordinal) && arg.EndsWith('}') && arg.IndexOf('}') == arg.Length - 1
            ? arg["${config:".Length..^1].Split(':')[0]
            : null;

    private static string Fill(string text, JsonObject configuration)
    {
        var start = text.IndexOf("${config:", StringComparison.Ordinal);
        while (start >= 0)
        {
            var end = text.IndexOf('}', start);
            if (end < 0)
            {
                break;
            }

            var parts = text[(start + "${config:".Length)..end].Split(':', 2);
            var value = configuration[parts[0]] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : parts.Length > 1 ? parts[1] : "";
            text = text[..start] + value + text[(end + 1)..];
            start = text.IndexOf("${config:", start + value.Length, StringComparison.Ordinal);
        }

        return text;
    }
}
