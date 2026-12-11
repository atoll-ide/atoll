using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WordPressPlugin.Core;

/// <summary>
/// Which PHP_CodeSniffer checks a file and against what: the project's own (Composer's
/// vendor/squizlabs/php_codesniffer) before the IDE's copy, the project's ruleset (phpcs.xml…) before
/// the plain "WordPress" standard.
/// </summary>
public sealed record PhpcsSetup(string Phpcs, string Phpcbf, string Standard, int TabWidth, bool ProjectCopy, string? Ruleset)
{
    /// <summary>The names PHP_CodeSniffer looks for, in its order.</summary>
    public static readonly string[] RulesetNames = [".phpcs.xml", "phpcs.xml", ".phpcs.xml.dist", "phpcs.xml.dist"];

    /// <summary>
    /// The setup for <paramref name="file"/>: folders from the file's up to <paramref name="root"/> are looked at.
    /// <paramref name="ideCopy"/> is the folder of the IDE's PHP_CodeSniffer, or null. Null when neither exists.
    /// </summary>
    public static PhpcsSetup? Find(string file, string root, string? ideCopy)
    {
        var folders = FoldersUp(Path.GetDirectoryName(Path.GetFullPath(file))!, Path.GetFullPath(root)).ToList();

        var ruleset = folders.SelectMany(f => RulesetNames.Select(n => Path.Combine(f, n))).FirstOrDefault(File.Exists);
        var standard = ruleset ?? "WordPress";
        var tabWidth = ruleset is null ? 4 : TabWidthOf(ruleset);

        var vendor = folders.Select(f => Path.Combine(f, "vendor", "squizlabs", "php_codesniffer", "bin"))
            .FirstOrDefault(b => File.Exists(Path.Combine(b, "phpcs")));
        if (vendor is not null)
        {
            return new PhpcsSetup(Path.Combine(vendor, "phpcs"), Path.Combine(vendor, "phpcbf"), standard, tabWidth, true, ruleset);
        }

        if (ideCopy is not null && File.Exists(Path.Combine(ideCopy, "bin", "phpcs")))
        {
            return new PhpcsSetup(Path.Combine(ideCopy, "bin", "phpcs"), Path.Combine(ideCopy, "bin", "phpcbf"), standard, tabWidth, false, ruleset);
        }

        return null;
    }

    /// <summary>The folder and its parents up to <paramref name="root"/> (only the folder when it is outside root).</summary>
    public static IEnumerable<string> FoldersUp(string folder, string root)
    {
        root = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var inside = folder.Equals(root, StringComparison.OrdinalIgnoreCase)
                     || folder.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        for (var current = folder; current is not null; current = Path.GetDirectoryName(current))
        {
            yield return current;
            if (!inside || current.Equals(root, StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }
        }
    }

    /// <summary>The ruleset's <c>&lt;arg name="tab-width" value="4"/&gt;</c>; the WordPress standards set 4, others count a tab as one.</summary>
    public static int TabWidthOf(string ruleset)
    {
        try
        {
            var text = File.ReadAllText(ruleset);
            var match = Regex.Match(text, """<arg\s+name\s*=\s*["']tab-width["']\s+value\s*=\s*["'](\d+)["']""");
            return match.Success ? int.Parse(match.Groups[1].Value) : text.Contains("WordPress", StringComparison.Ordinal) ? 4 : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 4;
        }
    }

    /// <summary>Arguments of the check: the text comes on standard input, the report as JSON.</summary>
    public IReadOnlyList<string> CheckArguments(string file) =>
        [Phpcs, "--report=json", "-q", "--no-colors", "--standard=" + Standard, "--stdin-path=" + file, "-"];

    /// <summary>Arguments of the fix: phpcbf prints the fixed text of standard input.</summary>
    public IReadOnlyList<string> FixArguments(string file) =>
        [Phpcbf, "-q", "--no-colors", "--standard=" + Standard, "--stdin-path=" + file, "-"];
}

/// <summary>Runs PHP with arguments and text on standard input; the IDE's PATH has the IDE's PHP.</summary>
public static class PhpProcess
{
    public sealed record Result(int ExitCode, string Output, string Errors);

    /// <summary>The result, or null when PHP did not start (it is not installed).</summary>
    public static async Task<Result?> RunAsync(IReadOnlyList<string> arguments, string input, string workingDirectory, TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo("php")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(info)!;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }

        using (process)
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            limit.CancelAfter(timeout);
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(limit.Token);
                var errors = process.StandardError.ReadToEndAsync(limit.Token);
                await process.StandardInput.WriteAsync(input.AsMemory(), limit.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(limit.Token);
                return new Result(process.ExitCode, await output, await errors);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }

                cancellationToken.ThrowIfCancellationRequested();
                return new Result(-1, "", ex is OperationCanceledException ? "timeout" : ex.Message);
            }
        }
    }
}
