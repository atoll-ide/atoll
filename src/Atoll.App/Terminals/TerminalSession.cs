using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using Atoll.App.Common;
using Atoll.Core.Terminal;
using Porta.Pty;
using SvcSystems.UI.Terminal;
using XTerm.Common;
using Atoll.Core.Localization;

namespace Atoll.App.Terminals;

/// <summary>
/// One terminal tab: a shell running in a pseudo console (ConPTY via Porta.Pty) and the
/// SvcSystems terminal control that draws it. Output is read on a background thread and fed to
/// the control on the UI thread in batches, so a flood of output does not freeze typing.
/// </summary>
public sealed class TerminalSession : ObservableObject, IDisposable
{
    private readonly ConcurrentQueue<byte[]> _pending = new();
    private IPtyConnection? _pty;
    private int _feedScheduled;
    private int _cols = 80;
    private int _rows = 24;
    private bool _disposed;
    private bool _exitRaised;
    private bool _isActive;
    private string _title;

    // Where the typed command starts: set by the shell's OSC 133;B mark (see ShellIntegration).
    private int _inputRow = -1;
    private int _inputColumn;
    private long _inputTrimmed;

    public TerminalSession(ShellProfile profile, string title)
    {
        Profile = profile;
        _title = title;

        Model = new TerminalControlModel(new TerminalOptions
        {
            Cols = _cols,
            Rows = _rows,
            Scrollback = 5000,
            ReflowOnResize = true,
        });
        View = new TerminalControl
        {
            Model = Model,
            FontFamily = new FontFamily("Cascadia Mono,Cascadia Code,Consolas,Courier New"),
            FontSize = 13,
            RightClickAction = RightClickAction.CopyOrPaste,
            IsVisible = false,
        };

        Avalonia.Automation.AutomationProperties.SetName(View, title);
        Avalonia.Automation.AutomationProperties.SetIsControlElementOverride(View, true);
        Avalonia.Automation.AutomationProperties.SetControlTypeOverride(View, Avalonia.Automation.Peers.AutomationControlType.Document);

        Reader = new TerminalReader(Model.Terminal.Engine);
        Model.UserInput += (_, e) => Reader.Typed(e.Data.Span);
        Model.UserInput += OnUserInput;
        Model.SizeChanged += OnSizeChanged;

        var engine = Model.Terminal.Engine;
        engine.ShellIntegrationMarkReceived += (_, e) =>
        {
            if (e.Mark == ShellIntegrationMark.CommandStart)
            {
                var buffer = engine.Buffer;
                _inputRow = buffer.YBase + buffer.Y;
                _inputColumn = buffer.X;
                _inputTrimmed = buffer.TrimmedLines;
                IsAtPrompt = true;
            }
            else if (e.Mark == ShellIntegrationMark.CommandExecuted)
            {
                IsAtPrompt = false;
            }
        };
        engine.OscReceived += (_, e) =>
        {
            if (e.Code == 633 && ShellIntegration.ParseCwd(e.Data) is { } cwd)
            {
                CurrentDirectory = cwd;
            }
        };
    }

    /// <summary>The shell waits for a command (between its prompt and Enter). Only known with shell integration.</summary>
    public bool IsAtPrompt { get; private set; }

    /// <summary>The shell's current folder as it reports it; the start folder until the first prompt.</summary>
    public string? CurrentDirectory { get; private set; }

    /// <summary>Raised on the UI thread after new shell output has been drawn into the terminal.</summary>
    public event Action? OutputFed;

    public ShellProfile Profile { get; }

    /// <summary>The output as text for a screen reader.</summary>
    public TerminalReader Reader { get; }

    public TerminalControlModel Model { get; }

    /// <summary>
    /// Redraws the terminal with the current palette resources. The control resolves colors
    /// only when it builds a text run and caches the runs by color index, and nothing repaints
    /// it when application resources change, so after a theme change the old colors stay
    /// until this is called. The cache has no public API, so it is cleared through reflection;
    /// if a newer version renames it, a font size nudge does the same (it clears the cache too).
    /// </summary>
    public void RefreshColors()
    {
        var clear = typeof(TerminalControl).GetMethod("ClearFormattedTextCache",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        if (clear is not null && clear.GetParameters().Length == 0)
        {
            clear.Invoke(View, null);
        }
        else
        {
            var size = View.FontSize;
            View.FontSize = size + 0.01;
            View.FontSize = size;
        }

        View.InvalidateVisual();
        foreach (var child in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(View))
        {
            child.InvalidateVisual();
        }
    }

    public TerminalControl View { get; }

    public DateTime StartedAt { get; private set; }

    public bool HasExited { get; private set; }

    public string Title
    {
        get => _title;
        set => Set(ref _title, value);
    }

    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }

    /// <summary>
    /// Raised once on the UI thread with the exit code when the shell ends, or with <see cref="StoppedExitCode"/>
    /// when the tab is closed before that.
    /// </summary>
    public event Action<TerminalSession, int>? Exited;

    /// <param name="extraEnvironment">Variables added for this process (a plugin's program).</param>
    public async Task StartAsync(string workingDirectory, IReadOnlyDictionary<string, string>? extraEnvironment = null)
    {
        StartedAt = DateTime.UtcNow;
        CurrentDirectory = workingDirectory;
        var (arguments, environment) = ShellIntegration.Prepare(Profile);
        foreach (var (name, value) in extraEnvironment ?? new Dictionary<string, string>())
        {
            environment[name] = value;
        }

        var options = new PtyOptions
        {
            Name = Profile.Name,
            App = Profile.Path,
            CommandLine = arguments,
            Cwd = workingDirectory,
            Cols = _cols,
            Rows = _rows,
            InheritEnvironment = true,
            Environment = environment,
        };

        try
        {
            var pty = await PtyProvider.SpawnAsync(options, CancellationToken.None);
            if (_disposed)
            {
                _ = Kill(pty);
                return;
            }

            _pty = pty;
            pty.ProcessExited += (_, e) => Dispatcher.UIThread.Post(() => OnExited(e.ExitCode));

            // The control may have measured itself while the shell was starting.
            if (_cols != 80 || _rows != 24)
            {
                pty.Resize(_cols, _rows);
            }

            var reader = pty.ReaderStream;
            _ = Task.Run(() => ReadLoopAsync(reader));
        }
        catch (Exception ex)
        {
            Model.Feed("\x1b[31m" + L.T("terminal.startFailed", "Could not start {0}: {1}", Profile.Path, ex.Message) + "\x1b[0m\r\n");
            HasExited = true;
            Title = L.T("terminal.errorTitle", "{0} · error", Profile.Name);
        }
    }

    /// <summary>
    /// The command typed after the prompt, up to the cursor; null when the shell is not at its prompt,
    /// has no integration, or a full-screen program (vim, less) is open.
    /// </summary>
    public string? GetInputBeforeCursor()
    {
        var engine = Model.Terminal.Engine;
        if (!IsAtPrompt || _inputRow < 0 || engine.IsAlternateBufferActive)
        {
            return null;
        }

        var buffer = engine.Buffer;
        var startRow = _inputRow - (int)(buffer.TrimmedLines - _inputTrimmed); // scrollback dropped old lines
        var cursorRow = buffer.YBase + buffer.Y;
        if (startRow < 0 || cursorRow < startRow || cursorRow - startRow > 50 || cursorRow >= buffer.Lines.Length)
        {
            return null;
        }

        var text = new StringBuilder();
        for (var row = startRow; row <= cursorRow; row++)
        {
            var line = buffer.Lines[row];
            if (line is null)
            {
                continue;
            }

            var from = row == startRow ? _inputColumn : 0;
            var to = row == cursorRow ? buffer.X : buffer.Cols;
            if (to > from)
            {
                text.Append(line.TranslateToString(false, from, to));
            }
        }

        return text.ToString();
    }

    /// <summary>Types text into the shell as if the user did (used to insert a completion).</summary>
    public void SendText(string text)
    {
        if (_pty is not { } pty || HasExited)
        {
            return;
        }

        try
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            Reader.Typed(bytes);
            pty.WriterStream.Write(bytes, 0, bytes.Length);
            pty.WriterStream.Flush();
        }
        catch (Exception)
        {
            // The shell is gone.
        }
    }

    /// <summary>Called when the user presses Enter: the command runs, the prompt is gone until the next one.</summary>
    public void MarkCommandSubmitted()
    {
        IsAtPrompt = false;
        Reader.Submitted();
    }

    /// <summary>Writes a message from the IDE itself (not from the shell) into the terminal.</summary>
    public void WriteNotice(string text) => Model.Feed($"\r\n\x1b[2m{text}\x1b[0m\r\n");

    private async Task ReadLoopAsync(Stream reader)
    {
        var buffer = new byte[16 * 1024];
        while (!_disposed)
        {
            int read;
            try
            {
                read = await reader.ReadAsync(buffer.AsMemory());
            }
            catch (Exception)
            {
                break; // the pipe is closed when the shell exits or is killed
            }

            if (read <= 0)
            {
                break;
            }

            _pending.Enqueue(buffer.AsSpan(0, read).ToArray());
            if (Interlocked.Exchange(ref _feedScheduled, 1) == 0)
            {
                // Below input priority: keystrokes are handled first, output catches up in batches.
                Dispatcher.UIThread.Post(FlushPending, DispatcherPriority.Background);
            }
        }
    }

    private void FlushPending()
    {
        Interlocked.Exchange(ref _feedScheduled, 0);
        var fed = false;
        while (_pending.TryDequeue(out var chunk))
        {
            if (!_disposed)
            {
                Model.Feed(chunk, chunk.Length);
                fed = true;
            }
        }

        if (fed)
        {
            OutputFed?.Invoke();
        }
    }

    private void OnUserInput(object? sender, TerminalUserInputEventArgs e)
    {
        if (_pty is not { } pty || HasExited)
        {
            return;
        }

        try
        {
            pty.WriterStream.Write(e.Data.Span);
            pty.WriterStream.Flush();
        }
        catch (Exception)
        {
            // The shell is gone; the exit event will report it.
        }
    }

    private void OnSizeChanged(object? sender, TerminalSizeChangedEventArgs e)
    {
        if (e.Cols <= 0 || e.Rows <= 0 || (e.Cols == _cols && e.Rows == _rows))
        {
            return;
        }

        _cols = e.Cols;
        _rows = e.Rows;
        try
        {
            _pty?.Resize(_cols, _rows);
        }
        catch (Exception)
        {
            // Resizing a shell that is exiting can fail; harmless.
        }
    }

    private void OnExited(int exitCode)
    {
        if (_disposed || HasExited)
        {
            return;
        }

        FlushPending();
        RaiseExited(exitCode);
    }

    private void RaiseExited(int exitCode)
    {
        HasExited = true;
        if (!_exitRaised)
        {
            _exitRaised = true;
            Exited?.Invoke(this, exitCode);
        }
    }

    /// <summary>
    /// Everything the tab shows (scrollback included) as lines, a line the terminal wrapped at its width
    /// joined back — a long path printed by a compiler stays one line.
    /// </summary>
    public List<string> ReadAllLines()
    {
        var lines = new List<string>();
        var buffer = Model.Terminal.Engine.Buffer;
        var current = new StringBuilder();
        for (var row = 0; row < buffer.Lines.Length; row++)
        {
            if (buffer.Lines[row] is not { } line)
            {
                continue;
            }

            if (!line.IsWrapped && row > 0)
            {
                lines.Add(current.ToString().TrimEnd());
                current.Clear();
            }

            current.Append(line.TranslateToString(false, 0, line.Length));
        }

        lines.Add(current.ToString().TrimEnd());
        return lines;
    }

    /// <summary>The exit code <see cref="Exited"/> reports for a process ended by <see cref="Stop"/>.</summary>
    public const int StoppedExitCode = int.MinValue;

    /// <summary>
    /// Ends the process and everything it started (a run's program, its compiler), keeping the tab and its
    /// output. A killed process raises no exit of its own, so <see cref="Exited"/> follows with <see cref="StoppedExitCode"/>.
    /// </summary>
    public void Stop()
    {
        if (_pty is { } pty && !HasExited)
        {
            _pty = null;
            _ = Kill(pty).ContinueWith(_ => Dispatcher.UIThread.Post(() => OnExited(StoppedExitCode)), TaskScheduler.Default);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Model.UserInput -= OnUserInput;
        Model.SizeChanged -= OnSizeChanged;
        if (_pty is { } pty)
        {
            _pty = null;
            _ = Kill(pty);
        }

        Model.Dispose();

        // The process is being killed and reports nothing itself: whoever opened the tab must still learn it is gone.
        RaiseExited(StoppedExitCode);
    }

    /// <summary>Kills the shell with its child processes (dev servers, watchers) off the UI thread.</summary>
    private static Task Kill(IPtyConnection pty)
    {
        return Task.Run(async () =>
        {
            try
            {
                if (!pty.HasExited)
                {
                    await pty.KillAsync(entireProcessTree: true, grace: null);
                }
            }
            catch (Exception)
            {
                // Already gone.
            }

            try
            {
                pty.Dispose();
            }
            catch (Exception)
            {
                // Nothing left to clean up.
            }
        });
    }
}
