using AvaloniaEdit.Document;
using Atoll.Sdk;

namespace Atoll.App.Editor;

/// <summary>A problem in the text; as a TextSegment it moves with the text while the user edits.</summary>
public sealed class DiagnosticSegment : TextSegment
{
    public DiagnosticSegment(string source, DiagnosticSeverity severity, string message, string? code)
    {
        Source = source;
        Severity = severity;
        Message = message;
        Code = code;
    }

    public string Source { get; }
    public DiagnosticSeverity Severity { get; }
    public string Message { get; }
    public string? Code { get; }

    /// <summary>Code that does nothing: drawn faded instead of underlined.</summary>
    public bool IsUnnecessary { get; init; }

    public bool IsDeprecated { get; init; }

    /// <summary>For the tooltip and the status bar: "message (source code)".</summary>
    public string Text => Code is null ? $"{Message} ({Source})" : $"{Message} ({Source} {Code})";
}
