using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;

namespace Atoll.Core.Toolchain;

/// <summary>
/// The environment of a "Developer Command Prompt": what vcvarsall.bat sets (PATH with cl.exe,
/// INCLUDE, LIB, LIBPATH…). Only the variables it changed or added are kept, so they can be laid
/// over the IDE's own environment when starting a build or clangd.
/// </summary>
public sealed record DevEnvironment(string VcVarsAll, string Architecture, IReadOnlyDictionary<string, string> Changed)
{
    public const string Marker = "===IDE-DEV-ENV===";

    /// <summary>Runs vcvarsall.bat in cmd and reads the environment it leaves behind. Takes a second or more.</summary>
    public static async Task<DevEnvironmentResult> CaptureAsync(ToolchainLookup lookup, string vcvarsall, string architecture, CancellationToken cancel = default)
    {
        var cmd = lookup.GetEnvironment("ComSpec") is { Length: > 0 } comspec ? comspec : "cmd.exe";
        // /s: cmd strips the outer quotes and keeps the inner ones. The marker separates vcvarsall's
        // banner (kept for the error message) from `set` output.
        var args = $"/d /s /c \"\"{vcvarsall}\" {architecture} && echo {Marker} && set\"";
        var output = await lookup.Run(cmd, args, TimeSpan.FromSeconds(60), cancel).ConfigureAwait(false);
        if (output is null)
        {
            return DevEnvironmentResult.Fail(L.T("vcvars.timeout", "vcvarsall.bat did not answer within 60 s"));
        }

        var before = Snapshot();
        return Parse(output.Output, before, vcvarsall, architecture);
    }

    /// <summary>Splits cmd output at the marker and keeps the variables that differ from <paramref name="before"/>.</summary>
    public static DevEnvironmentResult Parse(string output, IReadOnlyDictionary<string, string> before, string vcvarsall, string architecture)
    {
        var lines = output.Replace("\r", "").Split('\n');
        var markerAt = Array.FindIndex(lines, l => l.Trim() == Marker);
        if (markerAt < 0)
        {
            return DevEnvironmentResult.Fail(ErrorText(lines));
        }

        var changed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(markerAt + 1))
        {
            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue; // also skips cmd's hidden "=C:=C:\..." variables
            }

            var name = line[..eq];
            var value = line[(eq + 1)..];
            if (!before.TryGetValue(name, out var old) || old != value)
            {
                changed[name] = value;
            }
        }

        // vcvarsall can print an error and still return 0 when the architecture is wrong; without
        // these the environment is useless.
        if (!changed.ContainsKey("VCToolsInstallDir") || !changed.ContainsKey("INCLUDE"))
        {
            return DevEnvironmentResult.Fail(ErrorText(lines.Take(markerAt)));
        }

        return new DevEnvironmentResult(new DevEnvironment(vcvarsall, architecture, changed), null);
    }

    private static string ErrorText(IEnumerable<string> lines)
    {
        var text = lines.Where(l => l.Contains("ERROR", StringComparison.OrdinalIgnoreCase) || l.Contains("ошибк", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Trim())
            .FirstOrDefault();
        return text ?? L.T("vcvars.noEnv", "vcvarsall.bat did not set up the compiler environment");
    }

    private static Dictionary<string, string> Snapshot()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value)
            {
                result[key] = value;
            }
        }

        return result;
    }
}

public sealed record DevEnvironmentResult(DevEnvironment? Environment, string? Error)
{
    public static DevEnvironmentResult Fail(string error) => new(null, error);
}
