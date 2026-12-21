using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Atoll.Core.Running;

namespace Atoll.Core.Debugging;

/// <summary>
/// A debugger a language plugin brings ("contributes.debuggers" in plugin.json), shaped after VS Code's
/// "contributes.debuggers": its type, the languages it debugs, how to start its adapter, and the launch
/// configurations it starts with. The adapter runs as its own process only during a debugging session.
/// </summary>
public sealed class DebuggerContribution
{
    /// <summary>The "type" launch configurations name, e.g. "debugpy".</summary>
    public string Type { get; set; } = "";

    /// <summary>Other types launch configurations may name for it (VS Code's older "python" for "debugpy").</summary>
    public List<string> Aliases { get; set; } = new();

    /// <summary>What the IDE shows, e.g. "Python Debugger". Empty: the type.</summary>
    public string Label { get; set; } = "";

    /// <summary>Language ids whose files F5 debugs with it.</summary>
    public List<string> Languages { get; set; } = new();

    /// <summary>
    /// Languages whose files take breakpoints of this debugger but are not started by themselves: a .tsx file is part
    /// of a page, so F5 needs a configuration that opens the page.
    /// </summary>
    public List<string> BreakpointLanguages { get; set; } = new();

    /// <summary>
    /// Files of which one must exist for F5 to choose this debugger among several for the same language (chrome.exe
    /// for Chrome, else Edge); ${env:NAME} is filled in. Empty: always. A configuration that names the type is not
    /// affected.
    /// </summary>
    public List<string> PreferredIf { get; set; } = new();

    /// <summary>
    /// Values a launch configuration gets for the keys it does not have; ${dataDir} is a folder of the IDE that is kept
    /// between sessions (a browser's profile: <see cref="DebugLaunch.FreeDataFolderAsync"/>). A value that needs the
    /// project folder is left out when none is open.
    /// </summary>
    public JsonObject Defaults { get; set; } = new();

    /// <summary>
    /// The adapter's program: a name found through PATH (the IDE's tools come first) or a path; ${pluginDir},
    /// ${toolDir:id} and ${node} (the IDE's own Node.js, else "node" from PATH) are filled in.
    /// </summary>
    public string Command { get; set; } = "";

    public List<string> Args { get; set; } = new();

    /// <summary>Environment variables of the adapter process (the same placeholders).</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)] // keeps the case-insensitive dictionary
    public Dictionary<string, string> Env { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Programs (tool ids from "contributes.tools") that must be installed before the adapter starts.</summary>
    public List<string> Tools { get; set; } = new();

    /// <summary>
    /// Launch configurations as in VS Code's launch.json. The first one with "request": "launch" is what
    /// F5 uses for a file of <see cref="Languages"/> when no configuration is chosen.
    /// </summary>
    public List<JsonObject> InitialConfigurations { get; set; } = new();

    /// <summary>
    /// An "attach" configuration with an address ("connect": { "host", "port" }, or "host" and "port") talks to the
    /// adapter already listening there instead of starting <see cref="Command"/> — as VS Code's Python extension
    /// does for debugpy: a program started with "--listen" carries its own adapter.
    /// </summary>
    public bool ConnectOnAttach { get; set; }

    /// <summary>
    /// Steps run before the adapter when a configuration names ${prepared} (build the project, then print the
    /// program's path): see <see cref="DebugPrepare"/>.
    /// </summary>
    public List<DebugPrepareStep> Prepare { get; set; } = new();

    /// <summary>
    /// What ${prepared} becomes once the steps succeed, e.g. "${fileDirname}\${fileBasenameNoExtension}.exe" for a
    /// compiler that prints nothing. Empty: the last line the last step printed.
    /// </summary>
    public string PreparedProgram { get; set; } = "";

    /// <summary>
    /// The adapter is a server: it listens on ${port} (a free port the IDE picks, given in <see cref="Args"/>) instead
    /// of talking over stdin/stdout, and the IDE connects to it — as js-debug's dapDebugServer does. Its
    /// "startDebugging" requests (a child process, a worker) each get a new connection to the same port.
    /// </summary>
    public bool Server { get; set; }

    /// <summary>
    /// The adapter is the program's console: it runs in the terminal tab "🐞 name", where the program's output and
    /// input are, and talks over the named pipe ${pipe} (a fresh name the IDE picks, given in <see cref="Args"/>) —
    /// as PowerShell Editor Services does with -EnableConsoleRepl -DebugServicePipeName. The tab stays after the
    /// session; the adapter in it ends with the session.
    /// </summary>
    public bool Console { get; set; }

    /// <summary>
    /// With <see cref="Console"/>: the adapter's event asking for a key press in its console, so its input loop wakes up
    /// and runs what the debugger queued ("powerShell/sendKeyPress"); the IDE types one character, which the adapter
    /// discards.
    /// </summary>
    public string ConsoleKeyEvent { get; set; } = "";

    /// <summary>What the machine must have before the adapter starts (e.g. Xdebug in PHP): see <see cref="DebugCheck"/>.</summary>
    public List<DebugCheck> Checks { get; set; } = new();

    /// <summary>
    /// The id of a language server of the plugin whose files the adapter runs from (PowerShell Editor Services is
    /// both): nothing is downloaded twice; ${serverDir}, ${serverData} and ${serverHost} (the program the server
    /// runs in, e.g. pwsh) are filled in, and a missing server is offered first.
    /// </summary>
    public string LanguageServer { get; set; } = "";

    /// <summary>Labels for the adapter's exception filters by id, where its own are bare ids (netcoredbg: "all").</summary>
    public Dictionary<string, string> ExceptionFilterLabels { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Exception filters of the adapter not to offer, e.g. lldb-dap's Objective-C ones for C/C++.</summary>
    public List<string> HiddenExceptionFilters { get; set; } = new();

    /// <summary>How long to wait for the adapter to get ready, in seconds (adapters that compile first need longer).</summary>
    public int StartTimeout { get; set; } = 30;

    [JsonIgnore]
    public string PluginId { get; set; } = "";

    /// <summary>The plugin's folder, for ${pluginDir}.</summary>
    [JsonIgnore]
    public string PluginFolder { get; set; } = "";

    [JsonIgnore]
    public string DisplayName => Label.Length > 0 ? Label : Type;

    public bool IsValid => Type.Length > 0 && Command.Length > 0;

    public bool IsOfType(string type) =>
        string.Equals(Type, type, StringComparison.OrdinalIgnoreCase) || Aliases.Any(a => string.Equals(a, type, StringComparison.OrdinalIgnoreCase));

    public bool Debugs(string languageId) => Languages.Any(l => string.Equals(l, languageId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Files of the language get the breakpoint column.</summary>
    public bool TakesBreakpoints(string languageId) =>
        Debugs(languageId) || BreakpointLanguages.Any(l => string.Equals(l, languageId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether what F5 needs for this debugger is on the machine (<see cref="PreferredIf"/>).</summary>
    public bool IsPreferred(Func<string, bool> fileExists) =>
        PreferredIf.Count == 0 || PreferredIf.Any(path => fileExists(RunVariables.Expand(path, new RunContext(null, null))));

    /// <summary>The configuration F5 uses for a file: a copy of the first "launch" one, or null.</summary>
    public JsonObject? FileConfiguration() =>
        InitialConfigurations.FirstOrDefault(c => (string?)c["request"] is "launch")?.DeepClone() as JsonObject;
}

/// <summary>A step of <see cref="DebuggerContribution.Prepare"/>: a command, only for files of <see cref="Languages"/> when it names any.</summary>
public sealed class DebugPrepareStep : Atoll.Core.Running.RunCommand
{
    /// <summary>Language ids the step is for (C: clang, C++: clang++). Empty: every file.</summary>
    public List<string> Languages { get; set; } = new();

    public bool AppliesTo(string? languageId) =>
        Languages.Count == 0 || Languages.Any(l => string.Equals(l, languageId, StringComparison.OrdinalIgnoreCase));
}
