using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Atoll.Core.Terminal;

namespace Atoll.Sdk;

/// <summary>What the IDE offers to a plugin. All members are used on the UI thread.</summary>
public interface IIdeHost
{
    /// <summary>The main window: owner for dialogs, access to the clipboard.</summary>
    Window Window { get; }

    /// <summary>The open folder, or null.</summary>
    string? RootFolder { get; }

    /// <summary>Another folder was opened (or the folder was closed).</summary>
    event Action? RootFolderChanged;

    /// <summary>A file was saved from the editor (full path).</summary>
    event Action<string>? FileSaved;

    /// <summary>The window got focus: files may have changed outside the IDE.</summary>
    event Action? WindowActivated;

    /// <summary>
    /// Files or folders in the open folder were created, deleted or renamed outside the IDE (terminal,
    /// git, Explorer). Comes on the UI thread, once per burst; folders hidden in the tree are not watched.
    /// </summary>
    event Action? FilesChangedOnDisk;

    /// <summary>
    /// The user trusts this folder or file (it is in a trusted folder). Only then may a plugin run what the
    /// folder could control — git, a language server, the project's build, an AI agent — because a folder
    /// from elsewhere could run its own code through them (docs/SECURITY.md, S3).
    /// </summary>
    bool IsTrusted(string path);

    /// <summary>The user trusted a folder or took trust away: check <see cref="IsTrusted"/> again.</summary>
    event Action? TrustChanged;

    /// <summary>
    /// Trusts the open folder (without one, the active file's folder) — for a plugin's own "Доверять папке"
    /// button: call it only when the user pressed such a button.
    /// </summary>
    void TrustRootFolder();

    /// <summary>The theme colors changed (theme brushes are application resources: "Ide.Text", "Ide.Accent"...).</summary>
    event Action? ThemeChanged;

    /// <summary>Text in the status bar.</summary>
    void SetStatus(string text);

    /// <summary>The text editor: open files, their changes, completion and other extension points.</summary>
    IEditorService Editor { get; }

    /// <summary>
    /// Settings laid over a language server's own ones (a "languageServers" id of a language plugin, e.g. "php"):
    /// objects are merged, arrays are joined. A running server is told. Dispose the result to take them back.
    /// API version 6.
    /// </summary>
    IDisposable AddLanguageServerSettings(string serverId, System.Text.Json.Nodes.JsonObject settings) => NoOp.Instance;

    /// <summary>The folder of the IDE's own copy of a program from "contributes.tools" (by id), or null when it is not installed. API version 6.</summary>
    string? FindTool(string toolId) => null;

    /// <summary>
    /// The IDE's own copy of a program from "contributes.tools": its folder. When it is missing, the strip above
    /// the editor asks to download it (<paramref name="reason"/> says why); null when the user said no or it
    /// failed. API version 6.
    /// </summary>
    Task<string?> EnsureToolAsync(string toolId, string? reason = null) => Task.FromResult<string?>(null);

    /// <summary>
    /// Sends the IDE's downloads and the processes it starts from now on (terminals, git over https, npm, agents)
    /// through a local http proxy, until the result is disposed. It wins over the user's proxy in the settings;
    /// the system's settings are not touched, and processes already running keep what they have. API version 7.
    /// </summary>
    IDisposable UseProxy(Uri address) => NoOp.Instance;

    /// <summary>
    /// The proxy came, went or changed (a plugin's or the user's). A process of yours that uses the network was
    /// started with the old one: start it again. API version 7.
    /// </summary>
    event Action? ProxyChanged;

    // ---------- UI ----------

    /// <summary>
    /// A thin strip above the editor with a message and buttons: the way to ask or offer something
    /// (install a server, enable a plugin) without a window that takes the keyboard. One strip per
    /// <paramref name="id"/>: showing it again replaces the previous one. The first button is the main
    /// one. <paramref name="details"/> (what exactly will be downloaded, where it goes) opens under
    /// "Подробнее". The task gives the index of the pressed button, or -1 when the strip was closed
    /// with × or replaced.
    /// </summary>
    Task<int> ShowBannerAsync(string id, string text, IReadOnlyList<string> buttons, string? details = null);

    /// <summary>Removes the strip <paramref name="id"/> if it is shown (its task gives -1).</summary>
    void CloseBanner(string id);

    /// <summary>
    /// Adds a panel to the side islands: an icon in the narrow bar at the window's edge, the content in
    /// the island next to it. The content is created the first time the panel is opened, so a plugin
    /// costs nothing at startup for a panel nobody looks at. The user can move a panel to the right
    /// island and back (remembered by <see cref="SidePanelOptions.Id"/>).
    /// </summary>
    ISidePanel AddSidePanel(SidePanelOptions options);

    /// <summary>The older form: no icon (the bar shows the first letter of the title), the title is the id.</summary>
    ISidePanel AddSidePanel(string title, string? toolTip, Func<Control> createContent, Action? shown = null) =>
        AddSidePanel(new SidePanelOptions { Id = title, Title = title, ToolTip = toolTip, CreateContent = createContent, Shown = shown });

    /// <summary>
    /// Adds a command to the palette (Ctrl+Shift+P) and, with a gesture, a window shortcut.
    /// Dispose the result to remove both.
    /// </summary>
    IDisposable AddCommand(string title, KeyGesture? gesture, Action execute);

    /// <summary>
    /// The same with a stable id ("git.commit"): the user's key binding for the command is kept by it, so it
    /// survives a change of the UI language, which changes the title. Prefer this one (API 4).
    /// </summary>
    IDisposable AddCommand(string id, string title, KeyGesture? gesture, Action execute) => AddCommand(title, gesture, execute);

    /// <summary>
    /// Shows a control as a tab in the editor area. A tab with the same key is reused (activated);
    /// the control is shown as is, so the plugin keeps its state between openings.
    /// </summary>
    void OpenView(string key, string title, Control content);

    bool IsViewOpen(string key);

    void CloseView(string key);

    /// <summary>
    /// Opens a read-only diff in the editor area. A tab with the same key is reused and gets
    /// the new text. <paramref name="sourcePath"/> gives the tab its icon and tooltip.
    /// </summary>
    void OpenDiff(string key, string title, string sourcePath, string diffText);

    /// <summary>
    /// Attaches a control to the tab of an open file, shown next to the code or instead of it
    /// (see <see cref="IEditorPane"/>). <paramref name="createContent"/> runs the first time it is shown.
    /// A document has at most one pane: attaching another replaces the old one.
    /// </summary>
    IEditorPane AttachEditorPane(IEditorDocument document, string title, Func<Control> createContent);

    /// <summary>
    /// Adds marks to the file tree (colored names, a letter on the right). Dispose to remove them.
    /// </summary>
    IDisposable AddFileDecorations(IFileDecorationProvider provider);

    /// <summary>Opens a file in a tab (or activates its tab).</summary>
    Task OpenFileAsync(string path);

    /// <summary>Opens a file and puts the caret at a zero-based line and character (Alt+← comes back).</summary>
    Task OpenFileAtAsync(string path, int line, int character);

    /// <summary>The current theme is dark.</summary>
    bool IsDarkTheme { get; }

    // ---------- Open files ----------

    bool HasUnsavedFiles { get; }

    Task SaveAllAsync();

    /// <summary>
    /// Re-reads open files without unsaved edits from disk (after a branch switch, pull...).
    /// </summary>
    Task ReloadOpenFilesFromDiskAsync();

    // ---------- Terminal ----------

    /// <summary>Branch, remote and tag names for completion in the terminal; null removes them.</summary>
    void SetTerminalGitNames(ITerminalGitNames? provider);

    /// <summary>
    /// Opens a terminal tab with a program running in it (not a shell): the user talks to the program
    /// directly. The tab closes when the program ends normally; after an error it stays with the exit code.
    /// </summary>
    ITerminalTab OpenTerminal(TerminalRequest request);

    /// <summary>
    /// Adds an item to the terminal's menu of shells (under PowerShell, cmd, Git Bash…), e.g. "Claude Code":
    /// <paramref name="open"/> runs when it is picked. Dispose the result to remove it.
    /// </summary>
    IDisposable AddTerminalLauncher(string title, string? toolTip, Action open);
}

/// <summary>A program to run in a terminal tab (see <see cref="IIdeHost.OpenTerminal"/>).</summary>
public sealed class TerminalRequest
{
    /// <summary>The tab's title.</summary>
    public required string Title { get; init; }

    /// <summary>Full path of the program (.exe; a .cmd/.bat runs through cmd.exe).</summary>
    public required string Program { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>Where it runs; the open folder when null.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>Variables added to the IDE's environment for this program.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }
}

/// <summary>A terminal tab a plugin opened.</summary>
public interface ITerminalTab
{
    /// <summary>The program ended, or the tab was closed.</summary>
    bool HasExited { get; }

    /// <summary>Shows the terminal panel with this tab in front.</summary>
    void Activate();

    /// <summary>Closes the tab (stops the program if it still runs).</summary>
    void Close();

    /// <summary>The program ended, with its exit code; a tab closed before that gives a negative one (once, on the UI thread).</summary>
    event Action<int>? Exited;
}

/// <summary>A tab in the left island added by a plugin.</summary>
/// <summary>A panel of the side islands (see <see cref="IIdeHost.AddSidePanel(SidePanelOptions)"/>).</summary>
public sealed class SidePanelOptions
{
    /// <summary>Stable id ("git", "sftp"): the IDE remembers by it which island the panel is in.</summary>
    public required string Id { get; init; }

    public required string Title { get; init; }

    /// <summary>Added to the icon's tooltip after the title, e.g. the shortcut.</summary>
    public string? ToolTip { get; init; }

    /// <summary>
    /// SVG path data in a 24×24 box, drawn as a line in the theme's text color (so it follows the theme);
    /// see <see cref="UI.Icons"/>. Null: the first letter of the title.
    /// </summary>
    public string? Icon { get; init; }

    public required Func<Control> CreateContent { get; init; }

    /// <summary>
    /// The island the panel is in until the user moves it: the right one suits panels used next to the
    /// code (an AI chat, the server sync). The user's choice is remembered and wins.
    /// </summary>
    public SidePanelSide DefaultSide { get; init; } = SidePanelSide.Left;

    /// <summary>The island shows the title above the panel; false for a panel that draws its own header.</summary>
    public bool ShowTitle { get; init; } = true;

    /// <summary>Runs every time the user opens the panel.</summary>
    public Action? Shown { get; init; }
}

/// <summary>The left or the right side island.</summary>
public enum SidePanelSide
{
    Left,
    Right,
}

public interface ISidePanel : IDisposable
{
    /// <summary>The tab is the selected one.</summary>
    bool IsVisible { get; }

    /// <summary>Selects the tab (runs its "shown" callback).</summary>
    void Show();
}

/// <summary>Git names for terminal completion (see <see cref="IIdeHost.SetTerminalGitNames"/>).</summary>
public interface ITerminalGitNames
{
    Task<GitNames> GetAsync(string folder, CancellationToken cancellationToken);

    /// <summary>A command ran in the terminal: names may have changed.</summary>
    void Invalidate();
}

/// <summary>A handle that does nothing when disposed.</summary>
internal sealed class NoOp : IDisposable
{
    public static readonly NoOp Instance = new();

    public void Dispose()
    {
    }
}
