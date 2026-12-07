using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Atoll.Core.Toolchain;

/// <summary>Output of a finished program: exit code and what it printed (stdout and stderr together).</summary>
public sealed record ProcessOutput(int ExitCode, string Output);

/// <summary>What the toolchain search needs from the system; replaceable in tests.</summary>
public sealed class ToolchainLookup
{
    public required Func<string, bool> FileExists { get; init; }
    public required Func<string, bool> DirectoryExists { get; init; }
    /// <summary>Full paths of the subfolders, or empty when the folder is missing.</summary>
    public required Func<string, IEnumerable<string>> GetDirectories { get; init; }
    public required Func<string, string?> GetEnvironment { get; init; }
    /// <summary>Runs a program with a raw argument string; null when it could not start or timed out.</summary>
    public required Func<string, string, TimeSpan, CancellationToken, Task<ProcessOutput?>> Run { get; init; }
    /// <summary>Windows Kits root from the registry (KitsRoot10), or null.</summary>
    public Func<string?> KitsRootFromRegistry { get; init; } = () => null;
    public Architecture Architecture { get; init; } = RuntimeInformation.OSArchitecture;

    public static ToolchainLookup System { get; } = new()
    {
        FileExists = File.Exists,
        DirectoryExists = Directory.Exists,
        GetDirectories = path =>
        {
            try
            {
                return Directory.Exists(path) ? Directory.GetDirectories(path) : Array.Empty<string>();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        },
        GetEnvironment = Environment.GetEnvironmentVariable,
        Run = RunProcessAsync,
        KitsRootFromRegistry = ReadKitsRoot,
    };

    /// <summary>Every match on PATH in PATH order, trying PATHEXT extensions when the name has none.</summary>
    public IEnumerable<string> FindAllOnPath(string name)
    {
        var path = GetEnvironment("PATH") ?? "";
        var exts = Path.HasExtension(name)
            ? new[] { "" }
            : (GetEnvironment("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = raw.Trim().Trim('"');
            if (dir.Length == 0)
            {
                continue;
            }

            foreach (var ext in exts)
            {
                var candidate = Path.Combine(dir, name + ext);
                if (seen.Add(candidate) && FileExists(candidate))
                {
                    yield return candidate;
                }
            }
        }
    }

    private static string? ReadKitsRoot()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var key = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32)
                .OpenSubKey(@"SOFTWARE\Microsoft\Windows Kits\Installed Roots");
            return key?.GetValue("KitsRoot10") as string;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<ProcessOutput?> RunProcessAsync(string file, string arguments, TimeSpan timeout, CancellationToken cancel)
    {
        var info = new ProcessStartInfo(file, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        Process process;
        try
        {
            process = Process.Start(info) ?? throw new InvalidOperationException();
        }
        catch (Exception)
        {
            return null;
        }

        using (process)
        {
            process.StandardInput.Close();
            var output = new StringBuilder();
            var stdout = process.StandardOutput.ReadToEndAsync(cancel);
            var stderr = process.StandardError.ReadToEndAsync(cancel);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                output.Append(await stdout.ConfigureAwait(false)).Append(await stderr.ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // already gone
                }

                cancel.ThrowIfCancellationRequested();
                return null;
            }

            return new ProcessOutput(process.ExitCode, output.ToString());
        }
    }

    /// <summary>Names sorted as versions, newest first; names that are not versions go last.</summary>
    internal static IEnumerable<string> NewestFirst(IEnumerable<string> folders) =>
        folders.OrderByDescending(f => Version.TryParse(Path.GetFileName(f), out var v) ? v : new Version(0, 0));
}
