using System;
using System.Collections.Generic;

namespace Atoll.Core.Extensions;

/// <summary>
/// The "process" section of plugin.json: the extension is a separate program the IDE talks to over
/// JSON-RPC on its stdin/stdout (see docs/extensions.md). It is started only when needed.
/// </summary>
public sealed class ProcessSpec
{
    /// <summary>
    /// The program: a path relative to the plugin's folder ("bin/todo.exe") if such a file is there,
    /// else a command found on PATH ("node", "python").
    /// </summary>
    public string Command { get; set; } = "";

    /// <summary>Arguments; relative paths in them are relative to the plugin's folder (the working directory).</summary>
    public List<string> Args { get; set; } = new();

    /// <summary>Do not stop the process when idle (it watches something in the background).</summary>
    public bool KeepAlive { get; set; }
}

/// <summary>A command of an extension in the command palette: "contributes.commands".</summary>
public sealed class CommandContribution
{
    /// <summary>Sent back in "command/execute", e.g. "todo.refresh".</summary>
    public string Id { get; set; } = "";

    /// <summary>The text in the palette, e.g. "TODO: обновить список".</summary>
    public string Title { get; set; } = "";

    /// <summary>Optional shortcut, e.g. "Ctrl+Alt+T".</summary>
    public string? Key { get; set; }
}

/// <summary>A tab of an extension, described by the extension as data and drawn by the IDE: "contributes.views".</summary>
public sealed class ViewContribution
{
    public string Id { get; set; } = "";

    public string Title { get; set; } = "";

    public string? ToolTip { get; set; }

    /// <summary>Icon of a side panel: SVG path data in a 24×24 box, drawn as a line in the theme's color.</summary>
    public string? Icon { get; set; }

    /// <summary>"side" — a tab of the left island (default); "editor" — a tab next to the files.</summary>
    public string Location { get; set; } = ViewLocations.Side;
}

public static class ViewLocations
{
    public const string Side = "side";
    public const string Editor = "editor";
}

/// <summary>
/// When to start an extension before it is asked for anything ("activation" in plugin.json). Commands
/// and tabs start it anyway when used; these are for extensions that react to something by themselves.
/// </summary>
public static class ActivationEvents
{
    /// <summary>Right after the IDE has started.</summary>
    public const string OnStartup = "onStartup";

    private const string LanguagePrefix = "onLanguage:";

    /// <summary>"onLanguage:python" → "python": a file of that language was opened.</summary>
    public static string? Language(string activation) =>
        activation.StartsWith(LanguagePrefix, StringComparison.Ordinal) && activation.Length > LanguagePrefix.Length
            ? activation[LanguagePrefix.Length..]
            : null;
}
