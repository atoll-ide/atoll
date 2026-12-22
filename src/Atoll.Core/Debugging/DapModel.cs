using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Atoll.Core.Debugging;

// The Debug Adapter Protocol types the IDE uses (microsoft.github.io/debug-adapter-protocol/specification),
// read leniently: fields the IDE does not know are skipped, missing ones keep their defaults.

/// <summary>What the adapter supports (the "initialize" response). Only the parts the IDE uses.</summary>
public sealed class DapCapabilities
{
    public bool SupportsConfigurationDoneRequest { get; set; }
    public bool SupportsFunctionBreakpoints { get; set; }
    public bool SupportsConditionalBreakpoints { get; set; }
    public bool SupportsHitConditionalBreakpoints { get; set; }
    public bool SupportsLogPoints { get; set; }
    public bool SupportsEvaluateForHovers { get; set; }
    public bool SupportsSetVariable { get; set; }
    public bool SupportsRestartRequest { get; set; }
    public bool SupportsTerminateRequest { get; set; }
    public bool SupportTerminateDebuggee { get; set; }
    public bool SupportsExceptionInfoRequest { get; set; }
    public bool SupportsSingleThreadExecutionRequests { get; set; }
    public bool SupportsValueFormattingOptions { get; set; }
    public bool SupportsExceptionFilterOptions { get; set; }
    public List<DapExceptionFilter> ExceptionBreakpointFilters { get; set; } = new();
}

/// <summary>A kind of exception the adapter can stop on ("Raised", "Uncaught").</summary>
public sealed class DapExceptionFilter
{
    public string Filter { get; set; } = "";
    public string Label { get; set; } = "";
    public string? Description { get; set; }
    public bool Default { get; set; }
    public bool SupportsCondition { get; set; }
}

/// <summary>A file the adapter talks about: on disk (<see cref="Path"/>) or only in the adapter (<see cref="SourceReference"/> &gt; 0).</summary>
public sealed class DapSource
{
    public string? Name { get; set; }
    public string? Path { get; set; }
    public int SourceReference { get; set; }

    /// <summary>"normal", "emphasize" or "deemphasize" (library code shown dimmed).</summary>
    public string? PresentationHint { get; set; }
}

/// <summary>A breakpoint the IDE asks for, in one file. Lines and columns count from 1.</summary>
public sealed class DapSourceBreakpoint
{
    public int Line { get; set; }
    public int? Column { get; set; }

    /// <summary>Stop only when this expression is true.</summary>
    public string? Condition { get; set; }

    /// <summary>Stop only when hit this many times (the adapter's syntax, e.g. "5" or "&gt;= 5").</summary>
    public string? HitCondition { get; set; }

    /// <summary>A logpoint: print this (with {expressions}) instead of stopping.</summary>
    public string? LogMessage { get; set; }
}

/// <summary>A breakpoint as the adapter set it: <see cref="Verified"/> false — it could not be bound (yet).</summary>
public sealed class DapBreakpoint
{
    public int? Id { get; set; }
    public bool Verified { get; set; }
    public string? Message { get; set; }
    public DapSource? Source { get; set; }
    public int? Line { get; set; }
    public int? Column { get; set; }

    /// <summary>"pending", "failed"; null when verified.</summary>
    public string? Reason { get; set; }
}

public sealed class DapThread
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class DapStackFrame
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public DapSource? Source { get; set; }
    public int Line { get; set; }
    public int Column { get; set; }
    public int? EndLine { get; set; }
    public int? EndColumn { get; set; }

    /// <summary>"normal", "label" (a separator such as "[async]") or "subtle".</summary>
    public string? PresentationHint { get; set; }
}

/// <summary>A group of variables of a frame ("Locals", "Globals").</summary>
public sealed class DapScope
{
    public string Name { get; set; } = "";

    /// <summary>"arguments", "locals", "registers" or something else.</summary>
    public string? PresentationHint { get; set; }
    public int VariablesReference { get; set; }
    public int? NamedVariables { get; set; }
    public int? IndexedVariables { get; set; }

    /// <summary>Costly to read: the IDE does not open it on its own.</summary>
    public bool Expensive { get; set; }
}

public sealed class DapVariable
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string? Type { get; set; }

    /// <summary>&gt; 0: it has children, read with "variables".</summary>
    public int VariablesReference { get; set; }
    public int? NamedVariables { get; set; }
    public int? IndexedVariables { get; set; }

    /// <summary>An expression that gives this value (for "add to watch").</summary>
    public string? EvaluateName { get; set; }
}

/// <summary>What "exceptionInfo" returns: the exception the thread stopped on.</summary>
public sealed class DapExceptionInfo
{
    public string ExceptionId { get; set; } = "";
    public string? Description { get; set; }
    public string? BreakMode { get; set; }
    public DapExceptionDetails? Details { get; set; }

    /// <summary>One line for the user: the description's first line, else the details' message, with the exception's name.</summary>
    public string? Summary()
    {
        var text = FirstLine(Description) ?? FirstLine(Details?.Message);
        if (text is null)
        {
            return ExceptionId.Length > 0 ? ExceptionId : null;
        }

        return ExceptionId.Length > 0 && !text.Contains(ExceptionId, System.StringComparison.Ordinal) ? $"{ExceptionId}: {text}" : text;
    }

    private static string? FirstLine(string? text) =>
        text?.Split('\n', 2)[0].Trim() is { Length: > 0 } line ? line : null;
}

public sealed class DapExceptionDetails
{
    public string? Message { get; set; }
    public string? TypeName { get; set; }
}

/// <summary>What "evaluate" returns.</summary>
public sealed class DapEvaluateResult
{
    public string Result { get; set; } = "";
    public string? Type { get; set; }
    public int VariablesReference { get; set; }
    public int? NamedVariables { get; set; }
    public int? IndexedVariables { get; set; }
}

/// <summary>The program stopped: at a breakpoint, after a step, on an exception, on pause.</summary>
public sealed class DapStoppedEvent
{
    /// <summary>"step", "breakpoint", "exception", "pause", "entry", "goto", "function breakpoint", "data breakpoint"…</summary>
    public string Reason { get; set; } = "";
    public string? Description { get; set; }
    public int? ThreadId { get; set; }
    public bool PreserveFocusHint { get; set; }

    /// <summary>More about the reason, e.g. the exception's message.</summary>
    public string? Text { get; set; }
    public bool AllThreadsStopped { get; set; }
    public List<int>? HitBreakpointIds { get; set; }
}

public sealed class DapContinuedEvent
{
    public int ThreadId { get; set; }
    public bool AllThreadsContinued { get; set; }
}

/// <summary>Text from the adapter or the program.</summary>
public sealed class DapOutputEvent
{
    /// <summary>"console" (the adapter's own messages), "stdout", "stderr", "important", "telemetry"; null is "console".</summary>
    public string? Category { get; set; }
    public string Output { get; set; } = "";

    /// <summary>"start" / "startCollapsed" / "end" — groups of output.</summary>
    public string? Group { get; set; }
    public int VariablesReference { get; set; }
    public DapSource? Source { get; set; }
    public int? Line { get; set; }
}

public sealed class DapThreadEvent
{
    /// <summary>"started" or "exited".</summary>
    public string Reason { get; set; } = "";
    public int ThreadId { get; set; }
}

public sealed class DapBreakpointEvent
{
    /// <summary>"changed", "new" or "removed".</summary>
    public string Reason { get; set; } = "";
    public DapBreakpoint Breakpoint { get; set; } = new();
}

/// <summary>The adapter asks the IDE to start the program in a terminal (so it can read the keyboard).</summary>
public sealed class DapRunInTerminalArguments
{
    /// <summary>"integrated" or "external".</summary>
    public string? Kind { get; set; }
    public string? Title { get; set; }
    public string Cwd { get; set; } = "";
    public List<string> Args { get; set; } = new();

    /// <summary>Variables to set; a null value removes the variable.</summary>
    public Dictionary<string, string?>? Env { get; set; }
}

/// <summary>The answer to runInTerminal: the started process, if known.</summary>
public sealed record DapRunInTerminalResult(int? ProcessId, int? ShellProcessId = null);

internal static class DapJson
{
    public static T Read<T>(JsonElement element) where T : new()
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return new T();
        }

        try
        {
            return element.Deserialize<T>(Options) ?? new T();
        }
        catch (JsonException)
        {
            return new T(); // a field of the wrong type: better empty than a broken session
        }
    }

    public static List<T> ReadList<T>(JsonElement body, string property)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return new List<T>();
        }

        var result = new List<T>(array.GetArrayLength());
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            try
            {
                if (item.Deserialize<T>(Options) is { } value)
                {
                    result.Add(value);
                }
            }
            catch (JsonException)
            {
                // one broken item is skipped, the rest are kept
            }
        }

        return result;
    }

    /// <summary>camelCase like the protocol; numbers in strings are not accepted (the protocol has none).</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>Text for the Debug panel's console, which is not a terminal.</summary>
public static partial class DebugConsoleText
{
    /// <summary>Without color codes (ESC[0m): js-debug turns the styles of a page's console.log("%c…") into them.</summary>
    public static string Plain(string text) => text.Contains('\x1b') ? ColorCodes().Replace(text, "") : text;

    [System.Text.RegularExpressions.GeneratedRegex(@"\x1b\[[0-9;:]*m")]
    private static partial System.Text.RegularExpressions.Regex ColorCodes();
}
