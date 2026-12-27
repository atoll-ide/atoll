using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Atoll.Core.Settings;

/// <summary>
/// Turns between the windows of the IDE: every window is a process of its own, and they share the data folder.
/// Named after a path, so another profile (ATOLL_DATA_DIR) has locks of its own.
/// </summary>
public sealed class SharedLock : IDisposable
{
    private readonly Mutex _mutex;

    private SharedLock(Mutex mutex) => _mutex = mutex;

    /// <summary>
    /// Waits for the turn; null when it did not come in time. For short work on one thread: it has to be disposed
    /// on the thread that took it.
    /// </summary>
    public static SharedLock? Take(string path, TimeSpan timeout)
    {
        var mutex = new Mutex(initiallyOwned: false, NameOf(path));
        try
        {
            if (mutex.WaitOne(timeout))
            {
                return new SharedLock(mutex);
            }
        }
        catch (AbandonedMutexException)
        {
            return new SharedLock(mutex); // the window that had it is gone: the turn is ours
        }

        mutex.Dispose();
        return null;
    }

    public static string NameOf(string path) => @"Local\atoll-" + KeyOf(path);

    /// <summary>A short name for a path, whatever its letter case.</summary>
    public static string KeyOf(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant())))[..32];

    public void Dispose()
    {
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }

    /// <summary>A turn for long work (an install), held as an open file; it ends with the process whatever happens.</summary>
    public static async Task<IDisposable> WaitForFileAsync(string file, CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        while (true)
        {
            if (TryOpen(file) is { } held)
            {
                return held;
            }

            await Task.Delay(250, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A folder only this window uses: <paramref name="folder"/>, or "folder-2", "folder-3"… while other windows have
    /// the ones before. For data that cannot be shared. Taken until the result is disposed or the process ends.
    /// </summary>
    [PluginApi]
    public static (string Folder, IDisposable? Held) FreeFolder(string folder)
    {
        for (var i = 1; i < 100; i++)
        {
            var candidate = i == 1 ? folder : $"{folder}-{i}";
            Directory.CreateDirectory(candidate);
            if (TryOpen(Path.Combine(candidate, "in-use.lock")) is { } held)
            {
                return (candidate, held);
            }
        }

        return ($"{folder}-{Guid.NewGuid():N}", null);
    }

    internal static FileStream? TryOpen(string file)
    {
        try
        {
            return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // held, or just being deleted by the one who had it
        }
    }
}
