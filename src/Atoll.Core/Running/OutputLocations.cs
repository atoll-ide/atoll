using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Atoll.Core.Running;

/// <summary>A place in a source file a compiler or a program printed (1-based line and column; column 0: unknown).</summary>
public sealed record OutputLocation(string Path, int Line, int Column, string Severity, string Message)
{
    public bool IsError => Severity.Contains("error", StringComparison.OrdinalIgnoreCase);

    public override string ToString() => $"{System.IO.Path.GetFileName(Path)}:{Line}" + (Column > 0 ? $":{Column}" : "");
}

/// <summary>
/// Finds file locations in a run's output, in the forms compilers and runtimes print them: clang/gcc
/// ("a.cpp:12:5: error: …"), MSVC and the C# compiler ("a.cpp(12,5): error C2065: …"), Python
/// ("File "a.py", line 3"), PHP ("… in a.php on line 3"), Node ("(C:\a.js:3:7)"). Relative paths are taken
/// from the step's folder. Notes are left out; each place is listed once, in the order printed.
/// </summary>
public static class OutputLocations
{
    private static readonly Regex Clang = new(
        @"^(?<file>(?:[A-Za-z]:)?[^:*?""<>|\r\n]+?):(?<line>\d+):(?:(?<col>\d+):)?\s*(?<sev>fatal error|error|warning|note):\s*(?<msg>.*)$",
        RegexOptions.Compiled);

    private static readonly Regex Msvc = new(
        @"^\s*(?:\d+>)?(?<file>(?:[A-Za-z]:)?[^(:*?""<>|\r\n]+)\((?<line>\d+)(?:,(?<col>\d+))?(?:,\d+,\d+)?\)\s*:\s*(?<sev>fatal error|error|warning)\s*(?<code>[A-Z]+\d+)?\s*:\s*(?<msg>.*?)(?:\s+\[[^\]]+\])?$",
        RegexOptions.Compiled);

    private static readonly Regex Python = new(@"^\s*File ""(?<file>[^""<>]+)"", line (?<line>\d+)", RegexOptions.Compiled);

    private static readonly Regex Php = new(@"(?<sev>Parse error|Fatal error|Warning|Notice|error)\b:?\s*(?<msg>.*?)\s+in\s+(?<file>(?:[A-Za-z]:)?[^:*?""<>|\r\n]+?\.\w+)(?::| on line )(?<line>\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex Node = new(@"\((?<file>[A-Za-z]:\\[^:*?""<>|\r\n]+):(?<line>\d+):(?<col>\d+)\)", RegexOptions.Compiled);

    /// <param name="lines">The output, wrapped lines already joined.</param>
    /// <param name="folder">The folder relative paths start from.</param>
    /// <param name="exists">Whether a file exists (only real files are kept); default: File.Exists.</param>
    public static List<OutputLocation> Find(IEnumerable<string> lines, string folder, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var found = new List<OutputLocation>();
        var seen = new HashSet<(string, int, int)>();
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var match = Clang.Match(line) is { Success: true } c ? c
                : Msvc.Match(line) is { Success: true } m ? m
                : Python.Match(line) is { Success: true } p ? p
                : Php.Match(line) is { Success: true } php ? php
                : Node.Match(line) is { Success: true } n ? n
                : null;
            if (match is null)
            {
                continue;
            }

            var severity = match.Groups["sev"].Success ? match.Groups["sev"].Value.ToLowerInvariant() : "error";
            if (severity == "note")
            {
                continue;
            }

            var file = match.Groups["file"].Value.Trim();
            string full;
            try
            {
                full = System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(file) ? file : System.IO.Path.Combine(folder, file));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!exists(full))
            {
                continue;
            }

            var number = int.Parse(match.Groups["line"].Value);
            var column = match.Groups["col"].Success ? int.Parse(match.Groups["col"].Value) : 0;
            if (seen.Add((full.ToLowerInvariant(), number, column)))
            {
                var message = match.Groups["msg"].Success ? match.Groups["msg"].Value.Trim() : "";
                found.Add(new OutputLocation(full, number, column, severity, message));
            }
        }

        return found;
    }
}
