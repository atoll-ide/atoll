using System;
using System.IO;
using System.Threading;

namespace Atoll.Core.Files;

/// <summary>
/// Watches the open folder for files and folders created, deleted or renamed outside the IDE (terminal,
/// git, Explorer). Events inside folders the tree hides (.git,
/// node_modules, bin…) are skipped, and a burst of events (a checkout, an npm install) is reported once,
/// <see cref="Delay"/> after it quiets down. Writes into files are reported apart, through
/// <see cref="ContentChanged"/> (open tabs are compared with the disk then). Both come on a thread-pool thread.
/// </summary>
public sealed class FolderWatcher : IDisposable
{
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(250);

    private readonly string _root;
    private readonly FileSystemWatcher _watcher;
    private readonly ITimer _timer;
    private readonly ITimer _contentTimer;
    private readonly TimeSpan _delay;
    private int _disposed;

    /// <param name="time">Whose timers wait for the quiet; null: the system's (tests bring their own).</param>
    public FolderWatcher(string root, TimeSpan? delay = null, TimeProvider? time = null)
    {
        _root = Path.GetFullPath(root);
        _delay = delay ?? Delay;
        time ??= TimeProvider.System;
        _timer = time.CreateTimer(_ => Fire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _contentTimer = time.CreateTimer(_ => FireContent(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _watcher = new FileSystemWatcher(_root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024,
        };
        _watcher.Created += OnEvent;
        _watcher.Deleted += OnEvent;
        _watcher.Renamed += OnRenamed;
        _watcher.Changed += OnContentEvent;
        _watcher.Error += (_, _) => Request(); // buffer overflow: we do not know what changed, look again
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>Something visible in the tree may have changed: re-read the folders on screen.</summary>
    public event Action? Changed;

    /// <summary>A file was written to (its contents changed): compare what is open with the disk.</summary>
    public event Action? ContentChanged;

    /// <summary>True if a change at <paramref name="path"/> can matter to the tree or the file index.</summary>
    public static bool Matters(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            return false;
        }

        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (DirectoryReader.IgnoredDirectories.Contains(parts[i]))
            {
                return false;
            }
        }

        var name = parts[^1];
        return !DirectoryReader.IgnoredDirectories.Contains(name) && !DirectoryReader.IgnoredFiles.Contains(name);
    }

    private void OnEvent(object sender, FileSystemEventArgs e)
    {
        if (Matters(_root, e.FullPath))
        {
            Request();
        }
    }

    private void OnContentEvent(object sender, FileSystemEventArgs e)
    {
        if (Volatile.Read(ref _disposed) == 0 && Matters(_root, e.FullPath))
        {
            try
            {
                _contentTimer.Change(_delay, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void FireContent()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            ContentChanged?.Invoke();
        }
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        if (Matters(_root, e.FullPath) || Matters(_root, e.OldFullPath))
        {
            Request();
        }
    }

    private void Request()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            try
            {
                _timer.Change(_delay, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void Fire()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _timer.Dispose();
        _contentTimer.Dispose();
    }
}
